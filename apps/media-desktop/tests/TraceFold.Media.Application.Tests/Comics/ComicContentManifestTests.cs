using System.Security.Cryptography;
using TraceFold.Media.Application.Comics;
using Xunit;

namespace TraceFold.Media.Application.Tests.Comics;

public sealed class ComicContentManifestTests
{
    [Fact]
    public void Cbz_adapter_preserves_v1_identity_and_separates_content_from_zip_details()
    {
        string sha = new('A', 64);
        Guid id = ComicPageIdentity.Create(sha, 7, "10.png");
        var archive = new ComicArchiveManifest(sha, 200,
            [new(id, 7, 0, "10.png", ComicImageFormat.Png, 100, 60, 123, 1, 1)]);

        ComicSourceManifest common = ComicSourceManifest.FromArchive(archive);

        Assert.Equal(ComicSourceKind.CbzArchive, common.Kind);
        Assert.Same(archive, common.Archive);
        Assert.Equal(id, common.Pages[0].PageId);
        Assert.Equal(100, common.Pages[0].ContentLength);
        Assert.Null(common.Pages[0].ContentSha256);
        Assert.Equal(new ComicZipEntryDetails(7, 60, 123), common.Pages[0].Zip);
        Assert.Null(common.DirectoryFiles);
    }

    [Fact]
    public void Directory_identity_is_not_an_ordinal_or_a_zip_identity()
    {
        string sha = Convert.ToHexString(SHA256.HashData("page bytes"u8));
        Guid id = ComicDirectoryIdentity.PageId("chapter/2.png", sha);
        Assert.Equal(id, ComicDirectoryIdentity.PageId("chapter/2.png", sha.ToLowerInvariant()));
        Assert.NotEqual(id, ComicDirectoryIdentity.PageId("chapter/3.png", sha));
        Assert.NotEqual(id, ComicDirectoryIdentity.PageId("chapter/2.png", new string('B', 64)));
        Assert.NotEqual(id, ComicPageIdentity.Create(sha, 0, "chapter/2.png"));
    }

    [Fact]
    public void Directory_import_baseline_is_separate_from_name_natural_order_and_has_no_zip_fields()
    {
        string sha = new('A', 64);
        ComicContentPage[] pages = new[] { "10.png", "2.png" }.Select((path, index) => new ComicContentPage(
            ComicDirectoryIdentity.PageId(path, sha), path, index, ComicImageFormat.Png, 64, sha, 1, 1, null)).ToArray();

        ComicSourceManifest manifest = ComicSourceManifest.FromDirectory(
            pages.Select(page => new ComicDirectoryFile(page.RelativePath, page.ContentLength, sha)), [], pages);

        Assert.Equal(ComicSourceKind.ImageDirectory, manifest.Kind);
        Assert.Null(manifest.Archive);
        Assert.All(manifest.Pages, page => Assert.Null(page.Zip));
        Assert.Equal(new[] { 0, 1 }, manifest.Pages.Select(page => page.SourceOrder));
        Assert.Equal(new[] { pages[1].PageId, pages[0].PageId }, manifest.NaturalPageIds);
        Assert.Equal(128, manifest.ContentLength);
    }
}
