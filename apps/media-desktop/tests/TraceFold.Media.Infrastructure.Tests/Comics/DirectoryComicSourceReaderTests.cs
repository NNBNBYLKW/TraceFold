using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Infrastructure.Comics;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Comics;

[Trait("Effects", "OwnedDirectoryComicFilesystem")]
public sealed class DirectoryComicSourceReaderTests
{
    [Fact]
    public async Task Real_directory_inventory_has_actual_page_hashes_distinct_orders_and_no_zip_details()
    {
        string parent = ComicFixtures.DirectoryPath(), root = Directory.CreateDirectory(Path.Combine(parent, "source")).FullName;
        Directory.CreateDirectory(Path.Combine(root, "empty"));
        byte[] png = ComicFixtures.Png(), metadata = Encoding.UTF8.GetBytes("original metadata");
        await WriteNewAsync(Path.Combine(root, "10.png"), png, TestContext.Current.CancellationToken);
        await WriteNewAsync(Path.Combine(root, "2.png"), png, TestContext.Current.CancellationToken);
        await WriteNewAsync(Path.Combine(root, "notes.txt"), metadata, TestContext.Current.CancellationToken);
        var reader = new DirectoryComicSourceReader();

        ComicSourceManifest manifest = await reader.IndexAsync(root, ["10.png", "2.png"], TestContext.Current.CancellationToken);

        Assert.Equal(ComicSourceKind.ImageDirectory, manifest.Kind);
        Assert.Null(manifest.Archive);
        Assert.Equal(3, manifest.DirectoryFiles!.Count);
        Assert.Equal(new[] { "empty" }, manifest.Directories);
        Assert.Equal(png.LongLength * 2 + metadata.LongLength, manifest.SourceLength);
        Assert.Equal(new[] { "10.png", "2.png" }, manifest.Pages.Select(page => page.RelativePath));
        Assert.Equal(new[] { manifest.Pages[1].PageId, manifest.Pages[0].PageId }, manifest.NaturalPageIds);
        Assert.All(manifest.Pages, page =>
        {
            Assert.Null(page.Zip);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(png)), page.ContentSha256);
        });
        var binding = new ComicLibraryBinding(Path.Combine(parent, "unused.db"), parent);
        var source = new LibraryComicContentSource(binding, new ComicSourceReader(new CbzArchiveReader(), reader));
        await using IComicSourceSession session = await source.OpenAsync(Guid.NewGuid(), "source", manifest,
            TestContext.Current.CancellationToken);
        await using ComicPageContent content = await session.OpenPageAsync(manifest.Pages[0].PageId, TestContext.Current.CancellationToken);
        Assert.False(content.Content.CanWrite);
        using var result = new MemoryStream(); await content.Content.CopyToAsync(result, TestContext.Current.CancellationToken);
        Assert.Equal(png, result.ToArray());
        Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(root, "10.png"), TestContext.Current.CancellationToken));
        Assert.False(File.Exists(binding.DatabasePath));
    }

    [Fact]
    public async Task Same_length_page_mutation_is_rejected_by_actual_hash_not_by_name_or_timestamp()
    {
        string parent = ComicFixtures.DirectoryPath(), root = Directory.CreateDirectory(Path.Combine(parent, "source")).FullName;
        string path = Path.Combine(root, "1.png"); byte[] original = ComicFixtures.Png();
        await WriteNewAsync(path, original, TestContext.Current.CancellationToken);
        var reader = new DirectoryComicSourceReader();
        ComicSourceManifest expected = await reader.IndexAsync(root, null, TestContext.Current.CancellationToken);
        await using IComicSourceSession session = await reader.OpenAsync(root, expected, TestContext.Current.CancellationToken);
        await WriteNewAsync(Path.Combine(parent, "before-page.png"), original, TestContext.Current.CancellationToken);
        byte[] changed = ComicFixtures.Png(2, 1); Assert.Equal(original.Length, changed.Length);
        // Deliberate mutation of this owned editable fixture, never production data.
        await File.WriteAllBytesAsync(path, changed, TestContext.Current.CancellationToken);

        ComicException page = await Assert.ThrowsAsync<ComicException>(() => session.OpenPageAsync(expected.Pages[0].PageId,
            TestContext.Current.CancellationToken));
        ComicException reopen = await Assert.ThrowsAsync<ComicException>(() => reader.OpenAsync(root, expected,
            TestContext.Current.CancellationToken));

        Assert.Equal(ComicErrorCode.SourceChanged, page.Code);
        Assert.Equal(ComicErrorCode.SourceChanged, reopen.Code);
    }

    [Theory]
    [InlineData("members")]
    [InlineData("page")]
    [InlineData("total")]
    [InlineData("depth")]
    public async Task Directory_budgets_are_enforced_before_returning_manifest(string budget)
    {
        string root = ComicFixtures.DirectoryPath();
        Directory.CreateDirectory(Path.Combine(root, "a", "b"));
        await WriteNewAsync(Path.Combine(root, "1.png"), ComicFixtures.Png(), TestContext.Current.CancellationToken);
        await WriteNewAsync(Path.Combine(root, "2.png"), ComicFixtures.Png(), TestContext.Current.CancellationToken);
        var limits = budget switch
        {
            "members" => new ComicDirectoryReadLimits { MaximumMembers = 1 },
            "page" => new ComicDirectoryReadLimits { MaximumPageBytes = 33 },
            "total" => new ComicDirectoryReadLimits { MaximumPageBytes = 100, MaximumTotalFileBytes = 100 },
            _ => new ComicDirectoryReadLimits { MaximumDepth = 1 }
        };

        ComicException failure = await Assert.ThrowsAsync<ComicException>(() => new DirectoryComicSourceReader(limits)
            .IndexAsync(root, null, TestContext.Current.CancellationToken));

        Assert.Equal(ComicErrorCode.ArchiveLimit, failure.Code);
    }

    [Fact]
    public async Task Directory_page_permit_wait_is_cancellable_and_dispose_returns_the_budget()
    {
        string root = ComicFixtures.DirectoryPath();
        await WriteNewAsync(Path.Combine(root, "1.png"), ComicFixtures.Png(), TestContext.Current.CancellationToken);
        var reader = new DirectoryComicSourceReader(new() { MaximumOpenPages = 1 });
        ComicSourceManifest manifest = await reader.IndexAsync(root, null, TestContext.Current.CancellationToken);
        await using IComicSourceSession session = await reader.OpenAsync(root, manifest, TestContext.Current.CancellationToken);
        await using ComicPageContent first = await session.OpenPageAsync(manifest.Pages[0].PageId, TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task<ComicPageContent> pending = session.OpenPageAsync(manifest.Pages[0].PageId, cancellation.Token);
        Assert.False(pending.IsCompleted); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await first.Content.DisposeAsync();
        await using ComicPageContent next = await session.OpenPageAsync(manifest.Pages[0].PageId, TestContext.Current.CancellationToken);
        Assert.True(next.Content.CanRead);
    }

    [Fact]
    public async Task Corrupt_page_has_typed_error_and_precancel_does_not_scan()
    {
        string root = ComicFixtures.DirectoryPath(); byte[] damaged = ComicFixtures.Png(); damaged[41] ^= 1;
        await WriteNewAsync(Path.Combine(root, "1.png"), damaged, TestContext.Current.CancellationToken);
        var reader = new DirectoryComicSourceReader();
        ComicSourceManifest manifest = await reader.IndexAsync(root, null, TestContext.Current.CancellationToken);
        await using IComicSourceSession session = await reader.OpenAsync(root, manifest, TestContext.Current.CancellationToken);
        ComicException failure = await Assert.ThrowsAsync<ComicException>(() => session.OpenPageAsync(manifest.Pages[0].PageId,
            TestContext.Current.CancellationToken));
        Assert.Equal(ComicErrorCode.PageCorrupt, failure.Code);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.IndexAsync(Path.Combine(root, "missing"), null, cancellation.Token));
    }

    [Fact]
    public async Task Directory_jpeg_uses_actual_content_hash_and_general_length()
    {
        string root = ComicFixtures.DirectoryPath();
        byte[] jpeg = await File.ReadAllBytesAsync(Path.Combine(ComicFixtures.WorkspaceRoot(), "apps", "media-api", "tests",
            "fixtures", "media", "photo.jpg"), TestContext.Current.CancellationToken);
        await WriteNewAsync(Path.Combine(root, "1.jpg"), jpeg, TestContext.Current.CancellationToken);
        var reader = new DirectoryComicSourceReader();
        ComicSourceManifest manifest = await reader.IndexAsync(root, null, TestContext.Current.CancellationToken);
        await using IComicSourceSession session = await reader.OpenAsync(root, manifest, TestContext.Current.CancellationToken);
        await using ComicPageContent page = await session.OpenPageAsync(manifest.Pages[0].PageId, TestContext.Current.CancellationToken);

        Assert.Equal(ComicImageFormat.Jpeg, page.Format);
        Assert.Equal(jpeg.LongLength, manifest.Pages[0].ContentLength);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(jpeg)), manifest.Pages[0].ContentSha256);
        Assert.Null(manifest.Pages[0].Zip);
        Assert.Equal(jpeg.LongLength, page.Content.Length);
    }

    [Fact]
    public async Task Import_count_is_rejected_before_enumerating_or_copying_a_supplied_list()
    {
        string root = ComicFixtures.DirectoryPath();
        await WriteNewAsync(Path.Combine(root, "1.png"), ComicFixtures.Png(), TestContext.Current.CancellationToken);
        var order = new RefuseEnumerationOrder();

        ComicException failure = await Assert.ThrowsAsync<ComicException>(() => new DirectoryComicSourceReader()
            .IndexAsync(root, order, TestContext.Current.CancellationToken));

        Assert.Equal(ComicErrorCode.OrderInvalid, failure.Code);
        Assert.False(order.EnumerationAttempted);
        Assert.False(order.IndexingAttempted);
    }

    private sealed class RefuseEnumerationOrder : IReadOnlyList<string>
    {
        public int Count => 2;
        public bool EnumerationAttempted { get; private set; }
        public bool IndexingAttempted { get; private set; }
        public string this[int index]
        { get { IndexingAttempted = true; throw new InvalidOperationException("fixture.order_must_not_be_copied"); } }
        public IEnumerator<string> GetEnumerator()
        { EnumerationAttempted = true; throw new InvalidOperationException("fixture.order_must_not_be_enumerated"); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static async Task WriteNewAsync(string path, byte[] bytes, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await stream.WriteAsync(bytes, token);
    }
}
