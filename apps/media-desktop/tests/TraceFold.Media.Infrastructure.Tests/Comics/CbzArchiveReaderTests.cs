using System.Security.Cryptography;
using System.Buffers.Binary;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Infrastructure.Comics;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Comics;

[Trait("Effects", "OwnedComicFilesystem")]
public sealed class CbzArchiveReaderTests
{
    [Fact]
    public async Task Index_preserves_source_order_and_page_ids_and_reads_only_requested_page()
    {
        var input = await ComicFixtures.ArchiveAsync(new[] { ("10.png", ComicFixtures.Png()),
            ("2.png", ComicFixtures.Png()), ("1.png", ComicFixtures.Png()) }, TestContext.Current.CancellationToken);
        var reader = new CbzArchiveReader();
        ComicArchiveManifest manifest = await reader.IndexAsync(input.Path, input.Sha, input.Length,
            TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "10.png", "2.png", "1.png" }, manifest.Pages.Select(page => page.EntryName));
        Assert.Equal(new[] { 0, 1, 2 }, manifest.Pages.Select(page => page.SourceOrder));
        Assert.Equal(new[] { manifest.Pages[2].PageId, manifest.Pages[1].PageId, manifest.Pages[0].PageId }, manifest.NaturalPageIds);
        await using IComicPageSession session = await reader.OpenAsync(input.Path, manifest, TestContext.Current.CancellationToken);
        await using ComicPageContent page = await session.OpenPageAsync(manifest.Pages[1].PageId, TestContext.Current.CancellationToken);
        Assert.False(page.Content.CanWrite);
        using var bytes = new MemoryStream(); await page.Content.CopyToAsync(bytes, TestContext.Current.CancellationToken);
        Assert.Equal(ComicFixtures.Png(), bytes.ToArray());
        await using FileStream original = File.OpenRead(input.Path);
        Assert.Equal(input.Sha, Convert.ToHexString(await SHA256.HashDataAsync(
            original, TestContext.Current.CancellationToken)));
    }

    [Theory]
    [InlineData("../escape.png")]
    [InlineData("/absolute.png")]
    [InlineData("C:/outside.png")]
    [InlineData("folder\\page.png")]
    public async Task Unsafe_members_are_rejected_without_extraction(string member)
    {
        var input = await ComicFixtures.ArchiveAsync(new[] { (member, ComicFixtures.Png()) }, TestContext.Current.CancellationToken);
        ComicException failure = await Assert.ThrowsAsync<ComicException>(() => new CbzArchiveReader()
            .IndexAsync(input.Path, input.Sha, input.Length, TestContext.Current.CancellationToken));
        Assert.Equal(ComicErrorCode.MemberPathInvalid, failure.Code);
        Assert.Equal(new[] { "fixture.cbz" }, Directory.GetFiles(Path.GetDirectoryName(input.Path)!).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Case_and_unicode_member_ambiguity_is_not_silently_selected()
    {
        var input = await ComicFixtures.ArchiveAsync(new[] { ("Page.png", ComicFixtures.Png()),
            ("page.png", ComicFixtures.Png()) }, TestContext.Current.CancellationToken);
        ComicException failure = await Assert.ThrowsAsync<ComicException>(() => new CbzArchiveReader()
            .IndexAsync(input.Path, input.Sha, input.Length, TestContext.Current.CancellationToken));
        Assert.Equal(ComicErrorCode.MemberAmbiguous, failure.Code);
    }

    [Theory]
    [InlineData("members")]
    [InlineData("page")]
    [InlineData("total")]
    [InlineData("pixels")]
    public async Task Resource_budgets_have_actual_consumers(string limit)
    {
        var input = await ComicFixtures.ArchiveAsync(new[] { ("1.png", ComicFixtures.Png()),
            ("2.png", ComicFixtures.Png(100, 100)) }, TestContext.Current.CancellationToken);
        var limits = limit switch
        {
            "members" => new CbzReadLimits { MaximumEntries = 1 },
            "page" => new CbzReadLimits { MaximumPageBytes = 33 },
            "total" => new CbzReadLimits { MaximumPageBytes = 100, MaximumTotalUncompressedBytes = 100 },
            _ => new CbzReadLimits { MaximumPixels = 1 }
        };
        ComicException failure = await Assert.ThrowsAsync<ComicException>(() => new CbzArchiveReader(limits)
            .IndexAsync(input.Path, input.Sha, input.Length, TestContext.Current.CancellationToken));
        Assert.Equal(ComicErrorCode.ArchiveLimit, failure.Code);
    }

    [Fact]
    public async Task Source_change_does_not_reuse_old_manifest_and_precancel_does_not_open()
    {
        var input = await ComicFixtures.ArchiveAsync(new[] { ("1.png", ComicFixtures.Png()) }, TestContext.Current.CancellationToken);
        ComicException changed = await Assert.ThrowsAsync<ComicException>(() => new CbzArchiveReader()
            .IndexAsync(input.Path, new string('A', 64), input.Length, TestContext.Current.CancellationToken));
        Assert.Equal(ComicErrorCode.SourceChanged, changed.Code);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new CbzArchiveReader()
            .IndexAsync(input.Path, input.Sha, input.Length, cancellation.Token));
    }

    [Fact]
    public async Task Outstanding_page_limit_is_cancellable_and_stream_disposal_releases_budget()
    {
        var input = await ComicFixtures.ArchiveAsync(new[] { ("1.png", ComicFixtures.Png()),
            ("2.png", ComicFixtures.Png()) }, TestContext.Current.CancellationToken);
        var reader = new CbzArchiveReader(new() { MaximumOpenPages = 1 });
        ComicArchiveManifest manifest = await reader.IndexAsync(input.Path, input.Sha, input.Length,
            TestContext.Current.CancellationToken);
        await using IComicPageSession session = await reader.OpenAsync(input.Path, manifest, TestContext.Current.CancellationToken);
        await using ComicPageContent first = await session.OpenPageAsync(manifest.Pages[0].PageId, TestContext.Current.CancellationToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task<ComicPageContent> pending = session.OpenPageAsync(manifest.Pages[1].PageId, cancellation.Token);
        Assert.False(pending.IsCompleted);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await first.Content.DisposeAsync();
        await using ComicPageContent next = await session.OpenPageAsync(manifest.Pages[1].PageId, TestContext.Current.CancellationToken);
        Assert.True(next.Content.CanRead);
    }

    [Fact]
    public async Task On_demand_corrupt_image_returns_page_error_instead_of_partial_content()
    {
        byte[] broken = ComicFixtures.Png(); broken[41] ^= 1; // Keep IHDR, damage IDAT CRC.
        var input = await ComicFixtures.ArchiveAsync(new[] { ("1.png", broken) }, TestContext.Current.CancellationToken);
        var reader = new CbzArchiveReader();
        ComicArchiveManifest manifest = await reader.IndexAsync(input.Path, input.Sha, input.Length,
            TestContext.Current.CancellationToken);
        await using IComicPageSession session = await reader.OpenAsync(input.Path, manifest, TestContext.Current.CancellationToken);
        ComicException failure = await Assert.ThrowsAsync<ComicException>(() => session.OpenPageAsync(
            manifest.Pages[0].PageId, TestContext.Current.CancellationToken));
        Assert.Equal(ComicErrorCode.PageCorrupt, failure.Code);
    }

    [Fact]
    public async Task Jpeg_repo_fixture_has_bounded_header_and_readonly_page_content()
    {
        byte[] jpeg = await File.ReadAllBytesAsync(Path.Combine(ComicFixtures.WorkspaceRoot(), "apps", "media-api",
            "tests", "fixtures", "media", "photo.jpg"), TestContext.Current.CancellationToken);
        var input = await ComicFixtures.ArchiveAsync(new[] { ("1.jpg", jpeg) }, TestContext.Current.CancellationToken);
        var reader = new CbzArchiveReader();
        ComicArchiveManifest manifest = await reader.IndexAsync(input.Path, input.Sha, input.Length,
            TestContext.Current.CancellationToken);
        Assert.Equal(ComicImageFormat.Jpeg, manifest.Pages[0].Format);
        await using IComicPageSession session = await reader.OpenAsync(input.Path, manifest, TestContext.Current.CancellationToken);
        await using ComicPageContent page = await session.OpenPageAsync(manifest.Pages[0].PageId, TestContext.Current.CancellationToken);
        Assert.Equal(jpeg.Length, page.Content.Length);
    }

    [Fact]
    public async Task Last_eocd_in_comment_is_rejected_by_preflight_before_bcl_materialization()
    {
        var input = await ComicFixtures.ArchiveAsync(new[] { ("1.png", ComicFixtures.Png()) }, TestContext.Current.CancellationToken);
        byte[] original = await File.ReadAllBytesAsync(input.Path, TestContext.Current.CancellationToken);
        byte[] ambiguous = new byte[original.Length + 24];
        original.CopyTo(ambiguous, 0);
        int real = original.Length - 22, fake = original.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(ambiguous.AsSpan(real + 20, 2), 24);
        original.AsSpan(real, 22).CopyTo(ambiguous.AsSpan(fake, 22));
        BinaryPrimitives.WriteUInt16LittleEndian(ambiguous.AsSpan(fake + 8, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(ambiguous.AsSpan(fake + 10, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(ambiguous.AsSpan(fake + 20, 2), 0); // Two trailing bytes remain.
        string path = Path.Combine(Path.GetDirectoryName(input.Path)!, "ambiguous.cbz");
        await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await output.WriteAsync(ambiguous, TestContext.Current.CancellationToken);
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        ComicException failure = await Assert.ThrowsAsync<ComicException>(() => CbzZipPreflight.ReadAsync(
            file, new CbzReadLimits { MaximumEntries = 1 }, TestContext.Current.CancellationToken));

        Assert.Equal(ComicErrorCode.ArchiveInvalid, failure.Code);
        // The old preflight skipped this last signature and returned one member;
        // this direct seam proves rejection occurs before constructing ZipArchive.
    }
}
