using TraceFold.Media.Application.Comics;
using TraceFold.Media.Infrastructure.Comics;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Comics;

[Trait("Effects", "OwnedComicFilesystem")]
public sealed class ComicSourceDispatchTests
{
    [Fact]
    public async Task Published_directory_volume_uses_the_same_page_source_with_original_times_and_no_database()
    {
        var token = TestContext.Current.CancellationToken;
        string library = ComicFixtures.DirectoryPath();
        string root = Directory.CreateDirectory(Path.Combine(library, "volume")).FullName;
        byte[] png = ComicFixtures.Png();
        await using (var output = new FileStream(Path.Combine(root, "1.png"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await output.WriteAsync(png, token);
        var directoryReader = new DirectoryComicSourceReader();
        ComicSourceManifest manifest = await directoryReader.IndexOriginalAsync(root, null, token);
        var binding = new ComicLibraryBinding(Path.Combine(library, "never-opened.db"), library);
        var source = new LibraryComicPageSource(binding, new ComicSourceReader(new CbzArchiveReader(), directoryReader));
        var volume = new ComicVolumeState(Guid.NewGuid(), "volume", manifest, ComicOrderKind.Source,
            manifest.Pages.Select(page => page.PageId), 0, new(null, 0, false, 0), Guid.NewGuid());

        await using IComicSourceSession session = await source.OpenSourceAsync(volume, token);
        Assert.Same(manifest, session.Manifest);
        Assert.Equal(ComicSourceKind.ImageDirectory, volume.SourceKind);
        Assert.Equal(ComicSourceTimeOrigin.OriginalDirectoryLastWriteUtc,
            session.Manifest.GetPageTime(manifest.Pages[0].PageId).Origin);
        Assert.Null(session.Manifest.Pages[0].Zip);
        await using ComicPageContent page = await session.OpenPageAsync(manifest.Pages[0].PageId, token);
        using var buffer = new MemoryStream();
        await page.Content.CopyToAsync(buffer, token);
        Assert.Equal(png, buffer.ToArray());
        Assert.Equal(ComicErrorCode.ArchiveUnsupported,
            (await Assert.ThrowsAsync<ComicException>(() => source.OpenAsync(volume, token))).Code);
        Assert.False(File.Exists(binding.DatabasePath));
        Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(root, "1.png"), token));
    }

    [Fact]
    public async Task Explicit_kind_dispatch_preserves_cbz_v1_page_ids_and_never_guesses_a_folder()
    {
        var archive = await ComicFixtures.ArchiveAsync(new[] { ("2.png", ComicFixtures.Png()) }, TestContext.Current.CancellationToken);
        var cbz = new CbzArchiveReader();
        ComicArchiveManifest original = await cbz.IndexAsync(archive.Path, archive.Sha, archive.Length,
            TestContext.Current.CancellationToken);
        var dispatcher = new ComicSourceReader(cbz, new DirectoryComicSourceReader());
        ComicSourceManifest common = await dispatcher.IndexAsync(new(ComicSourceKind.CbzArchive, archive.Path,
            archive.Sha, archive.Length), TestContext.Current.CancellationToken);

        Assert.Equal(original.Pages[0].PageId, common.Pages[0].PageId);
        Assert.Equal(original.Pages[0].EntryIndex, common.Pages[0].Zip!.EntryIndex);
        await using IComicSourceSession session = await dispatcher.OpenAsync(new(ComicSourceKind.CbzArchive, archive.Path), common,
            TestContext.Current.CancellationToken);
        await using ComicPageContent page = await session.OpenPageAsync(common.Pages[0].PageId, TestContext.Current.CancellationToken);
        Assert.Equal(ComicImageFormat.Png, page.Format);
        ComicException unknown = await Assert.ThrowsAsync<ComicException>(() => dispatcher.IndexAsync(
            new(ComicSourceKind.Unknown, Path.GetDirectoryName(archive.Path)!), TestContext.Current.CancellationToken));
        Assert.Equal(ComicErrorCode.ArchiveUnsupported, unknown.Code);
    }
}
