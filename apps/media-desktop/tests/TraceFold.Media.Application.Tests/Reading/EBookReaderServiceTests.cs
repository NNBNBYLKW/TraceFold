using System.Buffers.Binary;
using System.Security.Cryptography;
using System.IO.Compression;
using System.Text;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Reading;

public sealed class EBookReaderServiceTests
{
    private const string Filename = "book.PdF";
    private const string NormalizedFilename = "BOOK.PDF";
    private static readonly Guid AssetId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid SpaceId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid SessionEpoch =
        Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public async Task Open_binds_current_asset_space_content_and_holds_lease()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = PdfBytes("reader-bind");
            string path = Path.Combine(root, Filename);
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(path, content);
            var readUse = new TestReadUse(root);
            var lease = new TestLease(path, readUse);
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderSession session = await service.OpenAsync(
                Request(),
                TestContext.Current.CancellationToken);

            Assert.Equal(content, session.Content.ToArray());
            Assert.Equal(AssetId, session.Document.AssetId);
            Assert.Equal(SpaceId, session.Document.SpaceId);
            Assert.Equal(7, session.Document.MetadataVersion);
            Assert.Equal(EBookFormat.Pdf, session.Document.Format);
            Assert.Equal(
                Convert.ToHexString(SHA256.HashData(content)),
                session.Document.Sha256);
            Assert.Equal(0, lease.DisposeCalls);
            Assert.Equal(0, readUse.DisposeCalls);

            await session.DisposeAsync();
            Assert.Equal(1, lease.DisposeCalls);
            Assert.Equal(1, readUse.DisposeCalls);
            Assert.True(lease.ReadUseDisposed);

            await session.DisposeAsync();
            Assert.Equal(1, lease.DisposeCalls);
            Assert.Equal(1, readUse.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Metadata_change_during_read_rejects_and_releases_lease()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = PdfBytes("reader-change");
            string path = Path.Combine(root, Filename);
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto first = Details(path, content);
            LibraryAssetDetailsDto second = Details(
                path,
                content,
                metadataVersion: 8);
            int calls = 0;
            var readUse = new TestReadUse(root);
            var lease = new TestLease(path, readUse);
            var service = new EBookReaderService(
                new TestLibrary(() => ++calls == 1 ? first : second),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderException exception =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.binding_changed", exception.Code);
            Assert.Equal(1, lease.DisposeCalls);
            Assert.Equal(1, readUse.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Descriptor_from_another_asset_is_rejected_and_released()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = PdfBytes("reader-other-asset");
            string path = Path.Combine(root, Filename);
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(path, content);
            var readUse = new TestReadUse(root);
            var lease = new TestLease(
                path,
                readUse,
                descriptorAssetId: Guid.NewGuid());
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderException exception =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.binding_changed", exception.Code);
            Assert.Equal(1, lease.DisposeCalls);
            Assert.Equal(1, readUse.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Content_hash_mismatch_is_rejected_and_lease_is_released()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = PdfBytes("reader-hash");
            string path = Path.Combine(root, Filename);
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(
                path,
                content,
                sha256: new string('A', 64));
            var readUse = new TestReadUse(root);
            var lease = new TestLease(path, readUse);
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderException exception =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.source_changed", exception.Code);
            Assert.Equal(1, lease.DisposeCalls);
            Assert.Equal(1, readUse.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Different_normalized_leaf_is_rejected_even_when_bytes_match()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = PdfBytes("reader-other-leaf");
            string path = Path.Combine(root, Filename);
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(path, content);
            const string otherLeaf = "OTHER.PDF";
            var readUse = new TestReadUse(root, otherLeaf);
            var lease = new TestLease(
                path,
                readUse,
                normalizedRelativePath: otherLeaf);
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderException exception =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.binding_changed", exception.Code);
            Assert.Equal(1, lease.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Actual_filename_must_match_the_normalized_registered_child()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = PdfBytes("reader-card-leaf");
            string path = Path.Combine(root, Filename);
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(
                path,
                content,
                actualFilename: "OTHER.PDF",
                relativePath: Filename);
            var readUse = new TestReadUse(root);
            var lease = new TestLease(path, readUse);
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderException exception =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.binding_changed", exception.Code);
            Assert.Equal(1, lease.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Physical_root_rejection_is_binding_changed_and_retains_no_lease()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = PdfBytes("reader-outside-root");
            string path = Path.Combine(root, Filename);
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(path, content);
            var readUse = new TestReadUse(root);
            var lease = new TestLease(path, readUse);
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(accepted: false),
                new TestFileVerifier());

            EBookReaderException exception =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.binding_changed", exception.Code);
            Assert.Equal(1, lease.DisposeCalls);
            Assert.Equal(1, readUse.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task File_handle_identity_is_checked_before_first_byte_and_released()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = PdfBytes("reader-handle-identity");
            string path = Path.Combine(root, Filename);
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(path, content);
            var readUse = new TestReadUse(root);
            var lease = new TestLease(path, readUse);
            var verifier = new TestFileVerifier(reject: true);
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                verifier);

            EBookReaderException exception =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.binding_changed", exception.Code);
            Assert.Equal(1, verifier.Calls);
            Assert.Equal(Path.GetFullPath(path), verifier.ExpectedPath);
            Assert.Equal(1, lease.DisposeCalls);
            Assert.Equal(1, readUse.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Invalid_pdf_container_is_rejected_after_exact_byte_binding()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = "not a pdf"u8.ToArray();
            string path = Path.Combine(root, Filename);
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(path, content);
            var readUse = new TestReadUse(root);
            var lease = new TestLease(path, readUse);
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderException exception =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.invalid_content", exception.Code);
            Assert.Equal(1, lease.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Oversized_document_is_rejected_before_allocating_or_opening_content()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            string path = Path.Combine(root, Filename);
            LibraryAssetDetailsDto details = Details(
                path,
                Array.Empty<byte>(),
                size: EBookReaderLimits.MaximumDocumentBytes + 1);
            var readUse = new TestReadUse(root);
            var lease = new TestLease(path, readUse);
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderException exception =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.invalid_length", exception.Code);
            Assert.False(File.Exists(path));
            Assert.Equal(1, lease.DisposeCalls);
            Assert.Equal(1, readUse.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Final_lease_check_occurs_after_the_last_await()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = PdfBytes("reader-final-check");
            string path = Path.Combine(root, Filename);
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(path, content);
            var readUse = new TestReadUse(root);
            var lease = new TestLease(
                path,
                readUse,
                failEnsureCall: 5);
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            InvalidOperationException exception =
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.OpenAsync(
                        Request(),
                        TestContext.Current.CancellationToken));

            Assert.Equal("fixture final lease check", exception.Message);
            Assert.Equal(5, lease.EnsureCalls);
            Assert.Equal(1, lease.DisposeCalls);
            Assert.Equal(1, readUse.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Failed_open_cleanup_is_retained_and_retried_by_same_service()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = PdfBytes("reader-retained-cleanup");
            string path = Path.Combine(root, Filename);
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(
                path,
                content,
                size: 0);
            var firstReadUse = new TestReadUse(root);
            var firstLease = new TestLease(
                path,
                firstReadUse,
                failuresRemaining: 1);
            var secondReadUse = new TestReadUse(root);
            var secondLease = new TestLease(path, secondReadUse);
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(firstLease, secondLease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderException first =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.close_unknown", first.Code);
            Assert.Equal(1, firstLease.DisposeCalls);
            Assert.False(firstLease.ReadUseDisposed);

            details = Details(path, content);
            EBookReaderSession session = await service.OpenAsync(
                Request(),
                TestContext.Current.CancellationToken);

            Assert.Equal(2, firstLease.DisposeCalls);
            Assert.True(firstLease.ReadUseDisposed);
            Assert.Equal(0, secondLease.DisposeCalls);
            await session.DisposeAsync();
            Assert.Equal(1, secondLease.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Retained_open_cleanup_can_be_drained_without_reopening()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = PdfBytes("reader-drain-retained-cleanup");
            string path = Path.Combine(root, Filename);
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(
                path,
                content,
                size: 0);
            var readUse = new TestReadUse(root);
            var lease = new TestLease(
                path,
                readUse,
                failuresRemaining: 1);
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderException first =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.close_unknown", first.Code);
            Assert.False(lease.ReadUseDisposed);

            await service.RetryRetainedCleanupAsync(
                TestContext.Current.CancellationToken);

            Assert.Equal(2, lease.DisposeCalls);
            Assert.True(lease.ReadUseDisposed);
            Assert.Equal(1, readUse.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Session_close_failure_can_be_retried_with_same_lease()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = PdfBytes("reader-close");
            string path = Path.Combine(root, Filename);
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(path, content);
            var readUse = new TestReadUse(root);
            var lease = new TestLease(
                path,
                readUse,
                failuresRemaining: 1);
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());
            EBookReaderSession session = await service.OpenAsync(
                Request(),
                TestContext.Current.CancellationToken);

            await Assert.ThrowsAsync<IOException>(() =>
                session.DisposeAsync().AsTask());
            Assert.Equal(1, lease.DisposeCalls);
            Assert.False(lease.ReadUseDisposed);

            await session.DisposeAsync();
            Assert.Equal(2, lease.DisposeCalls);
            Assert.True(lease.ReadUseDisposed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Epub_spine_supplies_content_order_instead_of_zip_order()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = EpubBytes();
            string path = Path.Combine(root, "book.epub");
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(
                path,
                content,
                actualFilename: "book.epub",
                relativePath: "book.epub");
            var readUse = new TestReadUse(root, "BOOK.EPUB");
            var lease = new TestLease(
                path,
                readUse,
                normalizedRelativePath: "BOOK.EPUB");
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderSession session = await service.OpenAsync(
                Request(EBookFormat.Epub),
                TestContext.Current.CancellationToken);

            Assert.Equal(
                ["OEBPS/chapter2.xhtml", "OEBPS/chapter1.xhtml"],
                session.SpineItems
                    .OrderBy((item) => item.SpineIndex0)
                    .Select((item) => item.ArchivePath)
                    .ToArray());
            Assert.Equal(content, session.Content.ToArray());
            await session.DisposeAsync();
            Assert.Equal(1, lease.DisposeCalls);
            Assert.True(lease.ReadUseDisposed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Epub_nav_labels_depth_and_fragments_map_to_verified_spine()
    {
        const string navigation =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\" " +
            "xmlns:epub=\"http://www.idpf.org/2007/ops\"><body>" +
            "<nav epub:type=\"toc\"><ol>" +
            "<li><a href=\"chapter1.xhtml#tail\">目录后项</a></li>" +
            "<li><a href=\"./chapter2.xhtml\">目录前项</a><ol>" +
            "<li><a href=\"../OEBPS/chapter1.xhtml#deep\">嵌套后项</a></li>" +
            "</ol></li></ol></nav></body></html>";
        await using EpubSessionFixture fixture =
            await OpenEpubFixtureAsync(
                EpubBytes(navigationXhtml: navigation),
                TestContext.Current.CancellationToken);

        EBookReaderTableOfContents table =
            fixture.Session.TableOfContents;
        Assert.Equal(
            EBookReaderTableOfContentsStatus.Available,
            table.Status);
        Assert.Equal(
            ["目录后项", "目录前项", "嵌套后项"],
            table.Items.Select(item => item.Label).ToArray());
        Assert.Equal(
            [0, 0, 1],
            table.Items.Select(item => item.Depth).ToArray());
        Assert.Equal(
            [1, 0, 1],
            table.Items.Select(item => item.SpineIndex0).ToArray());
        Assert.Equal(
            ["OEBPS/chapter1.xhtml", "OEBPS/chapter2.xhtml",
                "OEBPS/chapter1.xhtml"],
            table.Items.Select(item => item.ArchivePath).ToArray());
        Assert.Equal(
            new string?[] { "tail", null, "deep" },
            table.Items.Select(item => item.Fragment).ToArray());

        Assert.Equal(
            ["OEBPS/chapter2.xhtml", "OEBPS/chapter1.xhtml"],
            fixture.Session.SpineItems
                .Select(item => item.ArchivePath)
                .ToArray());
    }

    [Fact]
    public async Task Epub_missing_invalid_and_unsupported_nav_degrades_to_empty_toc()
    {
        await using EpubSessionFixture missing =
            await OpenEpubFixtureAsync(
                EpubBytes(),
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderTableOfContentsStatus.Missing,
            missing.Session.TableOfContents.Status);
        Assert.Empty(missing.Session.TableOfContents.Items);

        await using EpubSessionFixture invalid =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    navigationXhtml:
                        "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
                        "<nav epub:type=\"toc\"><ol><li>"),
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderTableOfContentsStatus.Invalid,
            invalid.Session.TableOfContents.Status);
        Assert.Empty(invalid.Session.TableOfContents.Items);

        const string unsupported =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\" " +
            "xmlns:epub=\"http://www.idpf.org/2007/ops\"><body>" +
            "<nav epub:type=\"toc\"><ol>" +
            "<li><a href=\"https://example.invalid/book.xhtml\">外部</a></li>" +
            "<li><a href=\"missing.xhtml#missing\">不存在</a></li>" +
            "</ol></nav></body></html>";
        await using EpubSessionFixture unsupportedNav =
            await OpenEpubFixtureAsync(
                EpubBytes(navigationXhtml: unsupported),
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderTableOfContentsStatus.NoSupportedTargets,
            unsupportedNav.Session.TableOfContents.Status);
        Assert.Empty(unsupportedNav.Session.TableOfContents.Items);
        Assert.Equal(2, unsupportedNav.Session.SpineItems.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Epub2_spine_toc_ncx_maps_order_depth_and_fragments(
        bool includeExternalDoctype)
    {
        string doctype = includeExternalDoctype
            ? "<!DOCTYPE ncx PUBLIC \"-//NISO//DTD ncx 2005-1//EN\" " +
                "\"http://www.daisy.org/z3986/2005/ncx-2005-1.dtd\">"
            : string.Empty;
        string ncx =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            doctype +
            "<ncx xmlns=\"http://www.daisy.org/z3986/2005/ncx/\" " +
            "version=\"2005-1\"><head/><docTitle><text>NCX</text>" +
            "</docTitle><navMap>" +
            "<navPoint id=\"zip-first\"><navLabel><text>" +
            "NCX chapter zip first</text></navLabel>" +
            "<content src=\"chapter1.xhtml#zip-first\"/>" +
            "<navPoint id=\"spine-first\"><navLabel><text>" +
            "NCX chapter spine first</text></navLabel>" +
            "<content src=\"chapter2.xhtml#spine-first\"/>" +
            "</navPoint></navPoint></navMap></ncx>";
        await using EpubSessionFixture fixture =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    ncxXml: ncx,
                    spineReferencesNcx: true,
                    packageVersion: "2.0"),
                TestContext.Current.CancellationToken);

        EBookReaderTableOfContents table =
            fixture.Session.TableOfContents;
        Assert.Equal(
            EBookReaderTableOfContentsStatus.Available,
            table.Status);
        Assert.Equal(
            ["NCX chapter zip first", "NCX chapter spine first"],
            table.Items.Select(item => item.Label).ToArray());
        Assert.Equal(
            [0, 1],
            table.Items.Select(item => item.Depth).ToArray());
        Assert.Equal(
            [1, 0],
            table.Items.Select(item => item.SpineIndex0).ToArray());
        Assert.Equal(
            new string?[] { "zip-first", "spine-first" },
            table.Items.Select(item => item.Fragment).ToArray());
    }

    [Fact]
    public async Task Ncx_uses_first_valid_nav_label_and_bounds_excess_depth()
    {
        const int maximumDepth = 16;
        var ncx = new StringBuilder(
            "<ncx xmlns=\"http://www.daisy.org/z3986/2005/ncx/\"><navMap>");
        for (int depth = 0; depth <= maximumDepth + 1; depth += 1)
        {
            ncx.Append("<navPoint id=\"depth-")
                .Append(depth)
                .Append("\"><navLabel><text> </text></navLabel>")
                .Append("<navLabel><text>Level ")
                .Append(depth)
                .Append("</text></navLabel><content src=\"chapter")
                .Append(depth == maximumDepth ? "2" : "1")
                .Append(".xhtml\"/>");
        }

        for (int depth = 0; depth <= maximumDepth + 1; depth += 1)
            ncx.Append("</navPoint>");
        ncx.Append("</navMap></ncx>");

        await using EpubSessionFixture fixture =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    ncxXml: ncx.ToString(),
                    spineReferencesNcx: true,
                    packageVersion: "2.0"),
                TestContext.Current.CancellationToken);

        EBookReaderTableOfContents table =
            fixture.Session.TableOfContents;
        Assert.Equal(
            EBookReaderTableOfContentsStatus.Available,
            table.Status);
        Assert.Equal(maximumDepth + 1, table.Items.Count);
        Assert.Equal(
            Enumerable.Range(0, maximumDepth + 1).ToArray(),
            table.Items.Select(item => item.Depth).ToArray());
        Assert.Equal("Level 0", table.Items[0].Label);
        Assert.Equal("Level 16", table.Items[maximumDepth].Label);
        Assert.DoesNotContain(
            table.Items,
            item => item.Label == "Level 17");
    }

    [Fact]
    public async Task Epub3_nav_precedes_a_valid_spine_toc_ncx()
    {
        const string navigation =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\" " +
            "xmlns:epub=\"http://www.idpf.org/2007/ops\"><body>" +
            "<nav epub:type=\"toc\"><ol><li>" +
            "<a href=\"chapter1.xhtml\">EPUB3 nav first</a>" +
            "</li></ol></nav></body></html>";
        const string ncx =
            "<ncx xmlns=\"http://www.daisy.org/z3986/2005/ncx/\">" +
            "<navMap><navPoint id=\"ncx\"><navLabel><text>" +
            "Fallback NCX</text></navLabel>" +
            "<content src=\"chapter2.xhtml\"/>" +
            "</navPoint></navMap></ncx>";
        await using EpubSessionFixture fixture =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    navigationXhtml: navigation,
                    ncxXml: ncx,
                    spineReferencesNcx: true),
                TestContext.Current.CancellationToken);

        EBookReaderTocItem item =
            Assert.Single(fixture.Session.TableOfContents.Items);
        Assert.Equal("EPUB3 nav first", item.Label);
        Assert.Equal(1, item.SpineIndex0);
    }

    [Fact]
    public async Task Present_invalid_nav_does_not_fallback_to_valid_ncx()
    {
        const string ncx =
            "<ncx xmlns=\"http://www.daisy.org/z3986/2005/ncx/\">" +
            "<navMap><navPoint id=\"ncx\"><navLabel><text>" +
            "Should not be used</text></navLabel>" +
            "<content src=\"chapter2.xhtml\"/>" +
            "</navPoint></navMap></ncx>";
        await using EpubSessionFixture fixture =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    navigationXhtml:
                        "<html xmlns=\"http://www.w3.org/1999/xhtml\">" +
                        "<body><nav epub:type=\"toc\"><ol><li>",
                    ncxXml: ncx,
                    spineReferencesNcx: true),
                TestContext.Current.CancellationToken);

        Assert.Equal(
            EBookReaderTableOfContentsStatus.Invalid,
            fixture.Session.TableOfContents.Status);
        Assert.Empty(fixture.Session.TableOfContents.Items);
    }

    [Fact]
    public async Task Ncx_requires_authoritative_spine_toc_and_media_type()
    {
        const string ncx =
            "<ncx xmlns=\"http://www.daisy.org/z3986/2005/ncx/\">" +
            "<navMap><navPoint id=\"ncx\"><navLabel><text>" +
            "Unreferenced</text></navLabel>" +
            "<content src=\"chapter1.xhtml\"/>" +
            "</navPoint></navMap></ncx>";
        await using EpubSessionFixture unreferenced =
            await OpenEpubFixtureAsync(
                EpubBytes(ncxXml: ncx),
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderTableOfContentsStatus.Missing,
            unreferenced.Session.TableOfContents.Status);

        await using EpubSessionFixture wrongMediaType =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    ncxXml: ncx,
                    spineReferencesNcx: true,
                    ncxMediaType: "application/xhtml+xml"),
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderTableOfContentsStatus.Invalid,
            wrongMediaType.Session.TableOfContents.Status);
    }

    [Fact]
    public async Task Ncx_skips_invalid_targets_and_keeps_valid_order()
    {
        const string ncx =
            "<ncx xmlns=\"http://www.daisy.org/z3986/2005/ncx/\">" +
            "<navMap>" +
            "<navPoint id=\"missing\"><navLabel><text>Missing</text>" +
            "</navLabel><content src=\"missing.xhtml\"/></navPoint>" +
            "<navPoint id=\"valid\"><navLabel><text>Valid second</text>" +
            "</navLabel><content src=\"../OEBPS/chapter2.xhtml#middle\"/>" +
            "</navPoint>" +
            "<navPoint id=\"remote\"><navLabel><text>Remote</text>" +
            "</navLabel><content src=\"https://example.invalid/book.xhtml\"/>" +
            "</navPoint></navMap></ncx>";
        await using EpubSessionFixture fixture =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    ncxXml: ncx,
                    spineReferencesNcx: true),
                TestContext.Current.CancellationToken);

        EBookReaderTocItem item =
            Assert.Single(fixture.Session.TableOfContents.Items);
        Assert.Equal("Valid second", item.Label);
        Assert.Equal(0, item.SpineIndex0);
        Assert.Equal("middle", item.Fragment);
    }

    [Fact]
    public async Task Epub_nav_keeps_valid_chapters_and_skips_invalid_links()
    {
        const string navigation =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\" " +
            "xmlns:epub=\"http://www.idpf.org/2007/ops\"><body>" +
            "<nav epub:type=\"toc\"><ol>" +
            "<li><a href=\"missing.xhtml\">缺失目标</a></li>" +
            "<li><a href=\"chapter2.xhtml#verified\">有效目录名</a></li>" +
            "<li><a href=\"%C0%AF\">坏路径</a></li>" +
            "</ol></nav></body></html>";
        await using EpubSessionFixture fixture =
            await OpenEpubFixtureAsync(
                EpubBytes(navigationXhtml: navigation),
                TestContext.Current.CancellationToken);

        EBookReaderTableOfContents table =
            fixture.Session.TableOfContents;
        Assert.Equal(
            EBookReaderTableOfContentsStatus.Available,
            table.Status);
        EBookReaderTocItem item = Assert.Single(table.Items);
        Assert.Equal("有效目录名", item.Label);
        Assert.Equal(0, item.SpineIndex0);
        Assert.Equal("verified", item.Fragment);
    }

    [Fact]
    public async Task Plain_zip_renamed_to_epub_is_rejected_and_released()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = PlainZipBytes();
            string path = Path.Combine(root, "book.epub");
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(
                path,
                content,
                actualFilename: "book.epub",
                relativePath: "book.epub");
            var readUse = new TestReadUse(root, "BOOK.EPUB");
            var lease = new TestLease(
                path,
                readUse,
                normalizedRelativePath: "BOOK.EPUB");
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderException exception =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(EBookFormat.Epub),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.invalid_content", exception.Code);
            Assert.Equal(1, lease.DisposeCalls);
            Assert.True(lease.ReadUseDisposed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Missing_epub_spine_entry_is_rejected_and_released()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = EpubBytes(includeChapter2: false);
            string path = Path.Combine(root, "book.epub");
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(
                path,
                content,
                actualFilename: "book.epub",
                relativePath: "book.epub");
            var readUse = new TestReadUse(root, "BOOK.EPUB");
            var lease = new TestLease(
                path,
                readUse,
                normalizedRelativePath: "BOOK.EPUB");
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderException exception =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(EBookFormat.Epub),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.invalid_content", exception.Code);
            Assert.Equal(1, lease.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Epub_encryption_manifest_is_rejected_and_released()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = EpubBytes(includeEncryption: true);
            string path = Path.Combine(root, "book.epub");
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(
                path,
                content,
                actualFilename: "book.epub",
                relativePath: "book.epub");
            var readUse = new TestReadUse(root, "BOOK.EPUB");
            var lease = new TestLease(
                path,
                readUse,
                normalizedRelativePath: "BOOK.EPUB");
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderException exception =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(EBookFormat.Epub),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.invalid_content", exception.Code);
            Assert.Equal(1, lease.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Duplicate_epub_archive_name_is_rejected_and_released()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = EpubBytes(duplicateEncryption: true);
            string path = Path.Combine(root, "book.epub");
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(
                path,
                content,
                actualFilename: "book.epub",
                relativePath: "book.epub");
            var readUse = new TestReadUse(root, "BOOK.EPUB");
            var lease = new TestLease(
                path,
                readUse,
                normalizedRelativePath: "BOOK.EPUB");
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderException exception =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(EBookFormat.Epub),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.invalid_content", exception.Code);
            Assert.Equal(1, lease.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Duplicate_epub_spine_idref_is_rejected_and_released()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = EpubBytes(duplicateSpineIdRef: true);
            string path = Path.Combine(root, "book.epub");
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(
                path,
                content,
                actualFilename: "book.epub",
                relativePath: "book.epub");
            var readUse = new TestReadUse(root, "BOOK.EPUB");
            var lease = new TestLease(
                path,
                readUse,
                normalizedRelativePath: "BOOK.EPUB");
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderException exception =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(EBookFormat.Epub),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.invalid_content", exception.Code);
            Assert.Equal(1, lease.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Epub_actual_zip_mimetype_entry_must_match_canonical_local_header()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-").FullName;
        try
        {
            byte[] content = PrependCanonicalMimetypeHeader(
                EpubBytes(mimetype: "application/epub+ziq"));
            string path = Path.Combine(root, "book.epub");
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            LibraryAssetDetailsDto details = Details(
                path,
                content,
                actualFilename: "book.epub",
                relativePath: "book.epub");
            var readUse = new TestReadUse(root, "BOOK.EPUB");
            var lease = new TestLease(
                path,
                readUse,
                normalizedRelativePath: "BOOK.EPUB");
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());

            EBookReaderException exception =
                await Assert.ThrowsAsync<EBookReaderException>(() =>
                    service.OpenAsync(
                        Request(EBookFormat.Epub),
                        TestContext.Current.CancellationToken));

            Assert.Equal("ebook.reader.invalid_content", exception.Code);
            Assert.Equal(1, lease.DisposeCalls);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Epub_chapter_text_preserves_inline_boundaries_and_excludes_noncontent()
    {
        string chapter2 =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
            "<h1>第二章</h1>" +
            "<p>你<em>好</em>，世界</p>" +
            "<p>第二<br/>行 &amp; <strong>inline</strong></p>" +
            "<script>bad()</script><style>.bad{}</style>" +
            "<p hidden=\"hidden\">hidden attribute</p>" +
            "<p aria-hidden=\"true\">hidden aria</p>" +
            "<p style=\"display: none\">hidden style</p>" +
            "<img alt=\"image alt must not appear\" src=\"x.png\"/>" +
            "</body></html>";
        await using EpubSessionFixture fixture =
            await OpenEpubFixtureAsync(
                EpubBytes(chapter2Xhtml: chapter2),
                TestContext.Current.CancellationToken);

        EBookReaderChapterText chapter =
            await fixture.Service.ReadChapterTextAsync(
                fixture.Session,
                0,
                TestContext.Current.CancellationToken);

        Assert.Equal(EBookReaderChapterStatus.Readable, chapter.Status);
        Assert.Equal(0, chapter.SpineIndex0);
        Assert.Equal(2, chapter.SpineCount);
        Assert.Equal("c2", chapter.IdRef);
        Assert.Equal("OEBPS/chapter2.xhtml", chapter.ArchivePath);
        Assert.Equal("第二章", chapter.Heading);
        Assert.Equal(
            "第二章\n\n你好，世界\n\n第二\n行 & inline",
            chapter.Text);
        Assert.DoesNotContain("bad", chapter.Text);
        Assert.DoesNotContain("hidden", chapter.Text);
        Assert.DoesNotContain("image alt", chapter.Text);
    }

    [Fact]
    public async Task Epub_selection_preview_reads_the_exact_second_occurrence_and_releases_lease()
    {
        const string chapterText =
            "First paragraph. repeat this exact phrase. A.\n\n" +
            "Second paragraph. repeat this exact phrase. B.";
        int first = chapterText.IndexOf(
            "repeat this exact phrase",
            StringComparison.Ordinal);
        int second = chapterText.IndexOf(
            "repeat this exact phrase",
            first + 1,
            StringComparison.Ordinal);
        Assert.True(second > first);
        Assert.True(EBookReaderBookmarkSelectionRules.TryCreate(
            chapterText,
            second,
            "repeat this exact phrase".Length,
            out EBookReaderBookmarkSelection? selection));
        await using SelectionPreviewFixture fixture =
            await CreateSelectionPreviewFixtureAsync(
                ChapterWithTwoDuplicateParagraphs(),
                selection!,
                TestContext.Current.CancellationToken);

        EBookReaderBookmarkSelectionPreview preview =
            await fixture.Service.ReadSelectionPreviewAsync(
                fixture.Expected,
                TestContext.Current.CancellationToken);

        Assert.Equal("repeat this exact phrase", preview.Text);
        Assert.False(preview.IsTruncated);
        Assert.Equal(2, fixture.BookmarkStore.ListCalls);
        Assert.Equal(1, fixture.Lease.DisposeCalls);
        Assert.Equal(1, fixture.ReadUse.DisposeCalls);
    }

    [Fact]
    public async Task Epub_selection_preview_truncates_without_splitting_a_surrogate_pair()
    {
        string selected =
            new string('a', 158) + "😀" + new string('z', 20);
        string chapterText = "Prefix. " + selected + " suffix.";
        int start = chapterText.IndexOf(selected, StringComparison.Ordinal);
        Assert.True(EBookReaderBookmarkSelectionRules.TryCreate(
            chapterText,
            start,
            selected.Length,
            out EBookReaderBookmarkSelection? selection));
        await using SelectionPreviewFixture fixture =
            await CreateSelectionPreviewFixtureAsync(
                "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p>" +
                chapterText +
                "</p></body></html>",
                selection!,
                TestContext.Current.CancellationToken);

        EBookReaderBookmarkSelectionPreview preview =
            await fixture.Service.ReadSelectionPreviewAsync(
                fixture.Expected,
                TestContext.Current.CancellationToken);

        Assert.True(preview.IsTruncated);
        Assert.Equal(
            EBookReaderLimits.MaximumBookmarkSelectionPreviewCharacters
                - 1,
            preview.Text.Length);
        Assert.EndsWith("\u2026", preview.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(
            preview.Text,
            char.IsSurrogate);
        Assert.Equal(1, fixture.Lease.DisposeCalls);
    }

    [Fact]
    public async Task Epub_selection_preview_rejects_a_stale_selection_without_publishing_text()
    {
        const string selected = "repeat this exact phrase";
        const string oldText =
            "First paragraph. " + selected + ". A.\n\n" +
            "Second paragraph. " + selected + ". B.";
        int oldStart = oldText.LastIndexOf(
            selected,
            StringComparison.Ordinal);
        Assert.True(EBookReaderBookmarkSelectionRules.TryCreate(
            oldText,
            oldStart,
            selected.Length,
            out EBookReaderBookmarkSelection? staleSelection));
        await using SelectionPreviewFixture fixture =
            await CreateSelectionPreviewFixtureAsync(
                ChapterWithTwoDuplicateParagraphs(
                    secondPrefix: "Changed second paragraph. "),
                staleSelection!,
                TestContext.Current.CancellationToken);

        EBookReaderException exception =
            await Assert.ThrowsAsync<EBookReaderException>(() =>
                fixture.Service.ReadSelectionPreviewAsync(
                    fixture.Expected,
                    TestContext.Current.CancellationToken));

        Assert.Equal(
            "ebook.bookmark_preview.unavailable",
            exception.Code);
        Assert.Equal(1, fixture.Lease.DisposeCalls);
        Assert.Equal(1, fixture.ReadUse.DisposeCalls);
    }

    [Fact]
    public async Task Epub_selection_preview_release_failure_is_not_reported_as_success()
    {
        const string selected = "repeat this exact phrase";
        const string text =
            "Prefix. " + selected + ". Suffix.";
        int start = text.IndexOf(selected, StringComparison.Ordinal);
        Assert.True(EBookReaderBookmarkSelectionRules.TryCreate(
            text,
            start,
            selected.Length,
            out EBookReaderBookmarkSelection? selection));
        using var cancellation = new CancellationTokenSource();
        await using SelectionPreviewFixture fixture =
            await CreateSelectionPreviewFixtureAsync(
                "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p>" +
                text +
                "</p></body></html>",
                selection!,
                TestContext.Current.CancellationToken,
                leaseCloseFailures: 1,
                afterBookmarkList: listCalls =>
                {
                    if (listCalls == 2)
                    {
                        cancellation.Cancel();
                    }
                });

        EBookReaderException failed =
            await Assert.ThrowsAsync<EBookReaderException>(() =>
            fixture.Service.ReadSelectionPreviewAsync(
                fixture.Expected,
                cancellation.Token));

        Assert.Equal("ebook.reader.close_unknown", failed.Code);
        Assert.Equal(1, fixture.Lease.DisposeCalls);
        Assert.Equal(0, fixture.ReadUse.DisposeCalls);

        await fixture.Service.RetryRetainedCleanupAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(2, fixture.Lease.DisposeCalls);
        Assert.Equal(1, fixture.ReadUse.DisposeCalls);
    }

    [Fact]
    public async Task Epub_selection_preview_gate_retries_the_failed_owner_before_opening_another()
    {
        const string selected = "repeat this exact phrase";
        string chapter = ChapterWithTwoDuplicateParagraphs();
        const string chapterText =
            "First paragraph. repeat this exact phrase. A.\n\n" +
            "Second paragraph. repeat this exact phrase. B.";
        int start = chapterText.LastIndexOf(
            selected,
            StringComparison.Ordinal);
        Assert.True(EBookReaderBookmarkSelectionRules.TryCreate(
            chapterText,
            start,
            selected.Length,
            out EBookReaderBookmarkSelection? selection));
        var releaseFirstCleanup = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await using SelectionPreviewFixture fixture =
            await CreateSelectionPreviewFixtureAsync(
                chapter,
                selection!,
                TestContext.Current.CancellationToken,
                leaseCloseFailures: 1,
                firstLeaseDisposeGate: releaseFirstCleanup.Task,
                includeSecondLease: true);

        Task<EBookReaderBookmarkSelectionPreview> first =
            fixture.Service.ReadSelectionPreviewAsync(
                fixture.Expected,
                TestContext.Current.CancellationToken);
        await fixture.Lease.DisposeStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Task<EBookReaderBookmarkSelectionPreview> second =
            fixture.Service.ReadSelectionPreviewAsync(
                fixture.Expected,
                TestContext.Current.CancellationToken);
        Assert.False(second.IsCompleted);
        Assert.Equal(1, fixture.PreviewResolver.ResolveCalls);

        releaseFirstCleanup.TrySetResult();
        EBookReaderException firstFailure =
            await Assert.ThrowsAsync<EBookReaderException>(
                () => first);
        Assert.Equal(
            "ebook.reader.close_unknown",
            firstFailure.Code);
        EBookReaderBookmarkSelectionPreview preview =
            await second.WaitAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(selected, preview.Text);
        Assert.Equal(2, fixture.PreviewResolver.ResolveCalls);
        Assert.Equal(2, fixture.Leases[0].DisposeCalls);
        Assert.Equal(1, fixture.ReadUses[0].DisposeCalls);
        Assert.Equal(1, fixture.Leases[1].DisposeCalls);
        Assert.Equal(1, fixture.ReadUses[1].DisposeCalls);
    }

    [Fact]
    public async Task Epub_selection_preview_cancels_while_waiting_for_the_shared_session_gate()
    {
        const string selected = "repeat this exact phrase";
        string chapter = ChapterWithTwoDuplicateParagraphs();
        const string chapterText =
            "First paragraph. repeat this exact phrase. A.\n\n" +
            "Second paragraph. repeat this exact phrase. B.";
        int start = chapterText.LastIndexOf(
            selected,
            StringComparison.Ordinal);
        Assert.True(EBookReaderBookmarkSelectionRules.TryCreate(
            chapterText,
            start,
            selected.Length,
            out EBookReaderBookmarkSelection? selection));
        var releaseFirstCleanup = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await using SelectionPreviewFixture fixture =
            await CreateSelectionPreviewFixtureAsync(
                chapter,
                selection!,
                TestContext.Current.CancellationToken,
                firstLeaseDisposeGate: releaseFirstCleanup.Task,
                includeSecondLease: true);

        Task<EBookReaderBookmarkSelectionPreview> first =
            fixture.Service.ReadSelectionPreviewAsync(
                fixture.Expected,
                TestContext.Current.CancellationToken);
        await fixture.Lease.DisposeStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        using var secondCancellation = new CancellationTokenSource();
        Task<EBookReaderBookmarkSelectionPreview> second =
            fixture.Service.ReadSelectionPreviewAsync(
                fixture.Expected,
                secondCancellation.Token);
        secondCancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => second);
        Assert.Equal(1, fixture.PreviewResolver.ResolveCalls);
        releaseFirstCleanup.TrySetResult();
        _ = await first.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(1, fixture.PreviewResolver.ResolveCalls);
        Assert.Equal(1, fixture.Leases[0].DisposeCalls);
        Assert.Equal(0, fixture.Leases[1].DisposeCalls);
    }

    [Fact]
    public async Task Epub_chapter_anchors_bind_unique_visible_ids_to_final_utf16_text()
    {
        const string chapter2 =
            "<html xmlns=\"http://www.w3.org/1999/xhtml\">" +
            "<head><meta id=\"head-duplicate\"/></head><body>" +
            "<h1 id=\"hidden-duplicate\" hidden=\"hidden\">hidden</h1>" +
            "<p id=\"hidden-duplicate\">duplicate visible id</p>" +
            "<p id=\"head-duplicate\">document-wide duplicate</p>" +
            "<p id=\"same-a\">相同文字</p>" +
            "<p>😀 补充平面字符</p>" +
            "<p id=\"same-b\">相同文字</p>" +
            "<p id=\"target\">  前 <em>目标</em>   后 </p>" +
            "<p><span>left </span>" +
            "<span id=\"inline-target\">right</span></p>" +
            "</body></html>";
        await using EpubSessionFixture fixture =
            await OpenEpubFixtureAsync(
                EpubBytes(chapter2Xhtml: chapter2),
                TestContext.Current.CancellationToken);

        EBookReaderChapterText chapter =
            await fixture.Service.ReadChapterTextAsync(
                fixture.Session,
                0,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            "duplicate visible id\n\ndocument-wide duplicate\n\n" +
            "相同文字\n\n😀 补充平面字符\n\n相同文字\n\n" +
            "前 目标 后\n\nleft right",
            chapter.Text);
        EBookReaderChapterTextAnchor first = Assert.Single(
            chapter.Anchors,
            anchor => anchor.Id == "same-a");
        EBookReaderChapterTextAnchor second = Assert.Single(
            chapter.Anchors,
            anchor => anchor.Id == "same-b");
        EBookReaderChapterTextAnchor target = Assert.Single(
            chapter.Anchors,
            anchor => anchor.Id == "target");
        EBookReaderChapterTextAnchor inlineTarget = Assert.Single(
            chapter.Anchors,
            anchor => anchor.Id == "inline-target");
        Assert.Equal(
            "相同文字",
            chapter.Text.Substring(first.Start, first.Length));
        Assert.Equal(
            "相同文字",
            chapter.Text.Substring(second.Start, second.Length));
        Assert.NotEqual(first.Start, second.Start);
        Assert.Equal(
            "前 目标 后",
            chapter.Text.Substring(target.Start, target.Length));
        Assert.Equal(
            "right",
            chapter.Text.Substring(
                inlineTarget.Start,
                inlineTarget.Length));
        Assert.DoesNotContain(
            chapter.Anchors,
            anchor => anchor.Id == "hidden-duplicate");
        Assert.DoesNotContain(
            chapter.Anchors,
            anchor => anchor.Id == "head-duplicate");
    }

    [Fact]
    public async Task Epub_chapter_requires_xhtml_html_root_and_direct_body()
    {
        await using (EpubSessionFixture wrongRoot =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    chapter2Xhtml:
                        "<wrapper xmlns=\"http://www.w3.org/1999/xhtml\"><body>wrong</body></wrapper>"),
                TestContext.Current.CancellationToken))
        {
            EBookReaderChapterText result =
                await wrongRoot.Service.ReadChapterTextAsync(
                    wrongRoot.Session,
                    0,
                    TestContext.Current.CancellationToken);
            Assert.Equal(
                EBookReaderChapterStatus.InvalidContent,
                result.Status);
        }

        await using (EpubSessionFixture nestedBody =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    chapter2Xhtml:
                        "<html xmlns=\"http://www.w3.org/1999/xhtml\"><div><body>nested</body></div></html>"),
                TestContext.Current.CancellationToken))
        {
            EBookReaderChapterText result =
                await nestedBody.Service.ReadChapterTextAsync(
                    nestedBody.Session,
                    0,
                    TestContext.Current.CancellationToken);
            Assert.Equal(
                EBookReaderChapterStatus.InvalidContent,
                result.Status);
        }

        await using EpubSessionFixture hiddenRoot =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    chapter2Xhtml:
                        "<html xmlns=\"http://www.w3.org/1999/xhtml\" hidden=\"hidden\"><body><p>hidden root</p></body></html>"),
                TestContext.Current.CancellationToken);
        EBookReaderChapterText hiddenResult =
            await hiddenRoot.Service.ReadChapterTextAsync(
                hiddenRoot.Session,
                0,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderChapterStatus.NoReadableText,
            hiddenResult.Status);
    }

    [Fact]
    public async Task Epub_chapter_output_limit_is_exact_and_foreign_subtree_is_ignored()
    {
        string exact = new('a', EBookReaderLimits.MaximumChapterTextCharacters);
        await using (EpubSessionFixture exactFixture =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    chapter2Xhtml:
                        "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p>" +
                        exact +
                        "</p></body></html>"),
                TestContext.Current.CancellationToken))
        {
            EBookReaderChapterText result =
                await exactFixture.Service.ReadChapterTextAsync(
                    exactFixture.Session,
                    0,
                    TestContext.Current.CancellationToken);
            Assert.Equal(EBookReaderChapterStatus.Readable, result.Status);
            Assert.Equal(
                EBookReaderLimits.MaximumChapterTextCharacters,
                result.Text.Length);
        }

        await using (EpubSessionFixture overFixture =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    chapter2Xhtml:
                        "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p>" +
                        exact +
                        "b</p></body></html>"),
                TestContext.Current.CancellationToken))
        {
            EBookReaderChapterText result =
                await overFixture.Service.ReadChapterTextAsync(
                    overFixture.Session,
                    0,
                    TestContext.Current.CancellationToken);
            Assert.Equal(
                EBookReaderChapterStatus.BudgetExceeded,
                result.Status);
        }

        await using EpubSessionFixture foreign =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    chapter2Xhtml:
                        "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
                        "<p>visible</p><svg xmlns=\"http://www.w3.org/2000/svg\">" +
                        "<text>foreign</text></svg></body></html>"),
                TestContext.Current.CancellationToken);
        EBookReaderChapterText foreignResult =
            await foreign.Service.ReadChapterTextAsync(
                foreign.Session,
                0,
                TestContext.Current.CancellationToken);
        Assert.Equal("visible", foreignResult.Text);
    }

    [Fact]
    public async Task Epub_svg_chapter_does_not_block_reading_another_spine_item()
    {
        await using EpubSessionFixture fixture =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    chapter2Xhtml:
                        "<svg xmlns=\"http://www.w3.org/2000/svg\"><text>svg</text></svg>",
                    chapter2MediaType: "image/svg+xml"),
                TestContext.Current.CancellationToken);

        EBookReaderChapterText svg =
            await fixture.Service.ReadChapterTextAsync(
                fixture.Session,
                0,
                TestContext.Current.CancellationToken);
        EBookReaderChapterText text =
            await fixture.Service.ReadChapterTextAsync(
                fixture.Session,
                1,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            EBookReaderChapterStatus.UnsupportedMediaType,
            svg.Status);
        Assert.Empty(svg.Text);
        Assert.Equal(EBookReaderChapterStatus.Readable, text.Status);
        Assert.Contains("zip-first", text.Text);
    }

    [Fact]
    public async Task Epub_book_search_uses_spine_order_and_reports_unavailable_chapters()
    {
        await using EpubSessionFixture fixture =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    chapter1Xhtml:
                        "<svg xmlns=\"http://www.w3.org/2000/svg\"><text>alpha svg</text></svg>",
                    chapter1MediaType: "image/svg+xml",
                    chapter2Xhtml:
                        "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
                        "<h1>第二章</h1><p>开头 😀 Alpha</p>" +
                        "<p>第二次 alpha 结尾</p></body></html>"),
                TestContext.Current.CancellationToken);

        EBookReaderTextSearchResult result =
            await fixture.Service.SearchEpubTextAsync(
                fixture.Session,
                "alpha",
                TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Hits.Count);
        Assert.All(result.Hits, hit => Assert.Equal(0, hit.SpineIndex0));
        Assert.Equal("Alpha", result.Hits[0].MatchedText);
        Assert.Equal("alpha", result.Hits[1].MatchedText);
        Assert.Contains("😀", result.Hits[0].Snippet);
        Assert.Equal(2, result.ScannedChapterCount);
        Assert.Equal(1, result.UnavailableChapterCount);
        Assert.True(result.ScannedCharacterCount > 0);
        Assert.False(result.Limited);
    }

    [Fact]
    public async Task Epub_book_search_enforces_total_hit_bound()
    {
        string repeated = string.Join(
            ' ',
            Enumerable.Repeat("bounded-hit", 300));
        await using EpubSessionFixture fixture =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    chapter2Xhtml:
                        "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p>" +
                        repeated +
                        "</p></body></html>"),
                TestContext.Current.CancellationToken);

        EBookReaderTextSearchResult result =
            await fixture.Service.SearchEpubTextAsync(
                fixture.Session,
                "bounded-hit",
                TestContext.Current.CancellationToken);

        Assert.Equal(
            EBookReaderLimits.MaximumSearchHits,
            result.Hits.Count);
        Assert.True(result.Limited);
        Assert.Equal(1, result.ScannedChapterCount);
        Assert.Equal(0, result.UnavailableChapterCount);
    }

    [Fact]
    public async Task Epub_book_search_counts_unavailable_uncompressed_input_against_budget()
    {
        await using EpubSessionFixture fixture =
            await OpenEpubFixtureAsync(
                LargeHiddenEpubBytes(
                    chapterCount: 9,
                    characterCountPerChapter: 3_800_000),
                TestContext.Current.CancellationToken);

        EBookReaderTextSearchResult result =
            await fixture.Service.SearchEpubTextAsync(
                fixture.Session,
                "not-present",
                TestContext.Current.CancellationToken);

        Assert.Empty(result.Hits);
        Assert.True(result.Limited);
        Assert.Equal(8, result.ScannedChapterCount);
        Assert.Equal(8, result.UnavailableChapterCount);
        Assert.Equal(0, result.ScannedCharacterCount);
        Assert.True(result.ScannedInputBytes > 0);
        Assert.True(
            result.ScannedInputBytes
                <= EBookReaderLimits.MaximumSearchInputBytes);
    }

    [Fact]
    public async Task Epub_book_search_rejects_invalid_query_and_cancellation()
    {
        await using EpubSessionFixture fixture =
            await OpenEpubFixtureAsync(
                EpubBytes(),
                TestContext.Current.CancellationToken);

        EBookReaderException invalid =
            await Assert.ThrowsAsync<EBookReaderException>(() =>
                fixture.Service.SearchEpubTextAsync(
                    fixture.Session,
                    new string(
                        'x',
                        EBookReaderLimits.MaximumSearchQueryCharacters + 1),
                    TestContext.Current.CancellationToken));
        Assert.Equal("ebook.reader.invalid_search_query", invalid.Code);

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Service.SearchEpubTextAsync(
                fixture.Session,
                "search",
                canceled.Token));
    }

    [Fact]
    public async Task Epub_chapter_reports_no_text_invalid_dtd_and_depth_budget()
    {
        await using (EpubSessionFixture noText =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    chapter2Xhtml:
                        "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><img src=\"x\"/><script>bad</script></body></html>"),
                TestContext.Current.CancellationToken))
        {
            EBookReaderChapterText result =
                await noText.Service.ReadChapterTextAsync(
                    noText.Session,
                    0,
                    TestContext.Current.CancellationToken);
            Assert.Equal(
                EBookReaderChapterStatus.NoReadableText,
                result.Status);
        }

        await using (EpubSessionFixture invalid =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    chapter2Xhtml:
                        "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p>broken"),
                TestContext.Current.CancellationToken))
        {
            EBookReaderChapterText result =
                await invalid.Service.ReadChapterTextAsync(
                    invalid.Session,
                    0,
                    TestContext.Current.CancellationToken);
            Assert.Equal(
                EBookReaderChapterStatus.InvalidContent,
                result.Status);
        }

        await using (EpubSessionFixture dtd =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    chapter2Xhtml:
                        "<!DOCTYPE html [<!ENTITY local \"external\">]>" +
                        "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>&local;</body></html>"),
                TestContext.Current.CancellationToken))
        {
            EBookReaderChapterText result =
                await dtd.Service.ReadChapterTextAsync(
                    dtd.Session,
                    0,
                    TestContext.Current.CancellationToken);
            Assert.Equal(
                EBookReaderChapterStatus.InvalidContent,
                result.Status);
        }

        string deep = string.Concat(
            Enumerable.Repeat("<div>", 70))
            + "too deep"
            + string.Concat(Enumerable.Repeat("</div>", 70));
        await using EpubSessionFixture deepFixture =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    chapter2Xhtml:
                        "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
                        deep +
                        "</body></html>"),
                TestContext.Current.CancellationToken);
        EBookReaderChapterText deepResult =
            await deepFixture.Service.ReadChapterTextAsync(
                deepFixture.Session,
                0,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderChapterStatus.BudgetExceeded,
            deepResult.Status);

        string bytesOverBudget = new(
            'x',
            checked((int)EBookReaderLimits.MaximumChapterBytes + 1));
        await using EpubSessionFixture bytesFixture =
            await OpenEpubFixtureAsync(
                EpubBytes(
                    chapter2Xhtml:
                        "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><!--" +
                        bytesOverBudget +
                        "--></body></html>"),
                TestContext.Current.CancellationToken);
        EBookReaderChapterText bytesResult =
            await bytesFixture.Service.ReadChapterTextAsync(
                bytesFixture.Session,
                0,
                TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookReaderChapterStatus.BudgetExceeded,
            bytesResult.Status);
    }

    [Fact]
    public async Task Epub_session_spine_is_read_only_and_disposed_session_rejects_chapter_read()
    {
        EpubSessionFixture fixture = await OpenEpubFixtureAsync(
            EpubBytes(),
            TestContext.Current.CancellationToken);
        try
        {
            var mutable =
                Assert.IsAssignableFrom<IList<EBookReaderSpineItem>>(
                    fixture.Session.SpineItems);
            Assert.True(mutable.IsReadOnly);
            await fixture.Session.DisposeAsync();
            Assert.True(fixture.Lease.ReadUseDisposed);

            await Assert.ThrowsAsync<ObjectDisposedException>(() =>
                fixture.Service.ReadChapterTextAsync(
                    fixture.Session,
                    0,
                    TestContext.Current.CancellationToken));
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task Epub_session_invalidates_activity_as_soon_as_dispose_starts()
    {
        var disposeGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await using EpubSessionFixture fixture =
            await OpenEpubFixtureAsync(
                EpubBytes(),
                TestContext.Current.CancellationToken,
                disposeGate.Task);

        Task disposing = fixture.Session
            .DisposeAsync()
            .AsTask();
        Assert.False(disposing.IsCompleted);
        Assert.Throws<ObjectDisposedException>(
            () => fixture.Session.EnsureActive());
        Assert.False(fixture.Lease.ReadUseDisposed);

        disposeGate.TrySetResult();
        await disposing;
        Assert.True(fixture.Lease.ReadUseDisposed);
    }

    private static EBookReaderOpenRequest Request(
        EBookFormat format = EBookFormat.Pdf) =>
        new(AssetId, format, 7);

    private static byte[] LargeHiddenEpubBytes(
        int chapterCount,
        int characterCountPerChapter)
    {
        const string container =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<container xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\" version=\"1.0\">" +
            "<rootfiles><rootfile full-path=\"OEBPS/content.opf\" " +
            "media-type=\"application/oebps-package+xml\"/></rootfiles>" +
            "</container>";
        var manifest = new StringBuilder("<manifest>");
        var spine = new StringBuilder("<spine>");
        for (int index = 0; index < chapterCount; index += 1)
        {
            manifest.Append("<item id=\"c")
                .Append(index)
                .Append("\" href=\"chapter")
                .Append(index)
                .Append(".xhtml\" media-type=\"application/xhtml+xml\"/>");
            spine.Append("<itemref idref=\"c")
                .Append(index)
                .Append("\"/>");
        }
        manifest.Append("</manifest>");
        spine.Append("</spine>");
        string package =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\">" +
            manifest +
            spine +
            "</package>";

        using var output = new MemoryStream();
        using (var archive = new ZipArchive(
                   output,
                   ZipArchiveMode.Create,
                   leaveOpen: true))
        {
            WriteZipEntry(
                archive,
                "mimetype",
                "application/epub+zip",
                CompressionLevel.NoCompression);
            WriteZipEntry(
                archive,
                "META-INF/container.xml",
                container);
            WriteZipEntry(
                archive,
                "OEBPS/content.opf",
                package);
            for (int index = 0; index < chapterCount; index += 1)
            {
                WriteZipEntry(
                    archive,
                    $"OEBPS/chapter{index}.xhtml",
                    "<html xmlns=\"http://www.w3.org/1999/xhtml\" hidden=\"hidden\"><body><p>" +
                    new string('x', characterCountPerChapter) +
                    "</p></body></html>");
            }
        }
        return output.ToArray();
    }

    private static byte[] EpubBytes(
        bool includeChapter2 = true,
        bool includeEncryption = false,
        bool duplicateEncryption = false,
        bool duplicateSpineIdRef = false,
        string mimetype = "application/epub+zip",
        string? chapter1Xhtml = null,
        string? chapter2Xhtml = null,
        string? navigationXhtml = null,
        string chapter1MediaType = "application/xhtml+xml",
        string chapter2MediaType = "application/xhtml+xml",
        string? ncxXml = null,
        bool spineReferencesNcx = false,
        string ncxMediaType = "application/x-dtbncx+xml",
        string packageVersion = "3.0")
    {
        const string container =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<container xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\" version=\"1.0\">" +
            "<rootfiles><rootfile full-path=\"OEBPS/content.opf\" " +
            "media-type=\"application/oebps-package+xml\"/></rootfiles>" +
            "</container>";
        string package =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<package xmlns=\"http://www.idpf.org/2007/opf\" version=\"" +
            packageVersion + "\">" +
            "<manifest>" +
            "<item id=\"c2\" href=\"chapter2.xhtml\" media-type=\"" +
            chapter2MediaType +
            "\"/>" +
            "<item id=\"c1\" href=\"chapter1.xhtml\" media-type=\"" +
            chapter1MediaType +
            "\"/>" +
            (navigationXhtml is null
                ? string.Empty
                : "<item id=\"nav\" href=\"nav.xhtml\" " +
                    "media-type=\"application/xhtml+xml\" " +
                    "properties=\"nav\"/>") +
            (ncxXml is null
                ? string.Empty
                : "<item id=\"ncx\" href=\"toc.ncx\" media-type=\"" +
                    ncxMediaType + "\"/>") +
            "</manifest><spine" +
            (spineReferencesNcx ? " toc=\"ncx\"" : string.Empty) +
            "><itemref idref=\"c2\"/><itemref idref=\"" +
            (duplicateSpineIdRef ? "c2" : "c1") +
            "\"/></spine>" +
            "</package>";
        string chapter1 = chapter1Xhtml
            ?? "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>zip-first</body></html>";
        string chapter2 = chapter2Xhtml
            ?? "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>spine-first</body></html>";
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(
                   output,
                   ZipArchiveMode.Create,
                   leaveOpen: true))
        {
            WriteZipEntry(
                archive,
                "mimetype",
                mimetype,
                CompressionLevel.NoCompression);
            WriteZipEntry(
                archive,
                "META-INF/container.xml",
                container);
            WriteZipEntry(
                archive,
                "OEBPS/content.opf",
                package);
            WriteZipEntry(
                archive,
                "OEBPS/chapter1.xhtml",
                chapter1);
            if (includeChapter2)
            {
                WriteZipEntry(
                    archive,
                    "OEBPS/chapter2.xhtml",
                    chapter2);
            }
            if (navigationXhtml is not null)
            {
                WriteZipEntry(
                    archive,
                    "OEBPS/nav.xhtml",
                    navigationXhtml);
            }
            if (ncxXml is not null)
            {
                WriteZipEntry(
                    archive,
                    "OEBPS/toc.ncx",
                    ncxXml);
            }
            if (includeEncryption || duplicateEncryption)
            {
                WriteZipEntry(
                    archive,
                    "META-INF/encryption.xml",
                    "<encryption/>");
            }
            if (duplicateEncryption)
            {
                WriteZipEntry(
                    archive,
                    "META-INF/encryption.xml",
                    "<encryption><duplicate/></encryption>");
            }
        }
        return output.ToArray();
    }

    private static async Task<EpubSessionFixture> OpenEpubFixtureAsync(
        byte[] content,
        CancellationToken cancellationToken,
        Task? disposeGate = null)
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-chapter-").FullName;
        string path = Path.Combine(root, "book.epub");
        var readUse = new TestReadUse(root, "BOOK.EPUB");
        var lease = new TestLease(
            path,
            readUse,
            normalizedRelativePath: "BOOK.EPUB",
            disposeGate: disposeGate);
        try
        {
            await File.WriteAllBytesAsync(
                path,
                content,
                cancellationToken);
            LibraryAssetDetailsDto details = Details(
                path,
                content,
                actualFilename: "book.epub",
                relativePath: "book.epub");
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                new TestPreviewResolver(lease),
                new TestPathIdentityComparer(),
                new TestFileVerifier());
            EBookReaderSession session = await service.OpenAsync(
                Request(EBookFormat.Epub),
                cancellationToken);
            return new EpubSessionFixture(
                root,
                lease,
                session,
                service);
        }
        catch
        {
            Directory.Delete(root, recursive: true);
            throw;
        }
    }

    private static async Task<SelectionPreviewFixture>
        CreateSelectionPreviewFixtureAsync(
        string chapter2Xhtml,
        EBookReaderBookmarkSelection selection,
        CancellationToken cancellationToken,
        int leaseCloseFailures = 0,
        Action<int>? afterBookmarkList = null,
        Task? firstLeaseDisposeGate = null,
        bool includeSecondLease = false)
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-selection-preview-").FullName;
        string path = Path.Combine(root, "book.epub");
        byte[] content = EpubBytes(chapter2Xhtml: chapter2Xhtml);
        try
        {
            await File.WriteAllBytesAsync(
                path,
                content,
                cancellationToken);
            LibraryAssetDetailsDto details = Details(
                path,
                content,
                actualFilename: "book.epub",
                relativePath: "book.epub");
            var readUse = new TestReadUse(root, "BOOK.EPUB");
            var lease = new TestLease(
                path,
                readUse,
                failuresRemaining: leaseCloseFailures,
                normalizedRelativePath: "BOOK.EPUB",
                disposeGate: firstLeaseDisposeGate);
            var leases = new List<TestLease> { lease };
            var readUses = new List<TestReadUse> { readUse };
            if (includeSecondLease)
            {
                var secondReadUse = new TestReadUse(
                    root,
                    "BOOK.EPUB");
                leases.Add(new TestLease(
                    path,
                    secondReadUse,
                    normalizedRelativePath: "BOOK.EPUB"));
                readUses.Add(secondReadUse);
            }
            var bookmark = new EBookReaderBookmark(
                Guid.Parse(
                    "71000000-0000-0000-0000-000000000021"),
                0,
                2,
                "Shared marker",
                DateTimeOffset.UnixEpoch)
            {
                Selection = selection
            };
            var bookmarkStore = new TestBookmarkStore(
                [bookmark])
            {
                AfterList = afterBookmarkList
            };
            var previewResolver =
                new TestPreviewResolver([.. leases]);
            var service = new EBookReaderService(
                new TestLibrary(() => details),
                previewResolver,
                new TestPathIdentityComparer(),
                new TestFileVerifier(),
                bookmarkStore);
            var expected = new EBookReaderBookmarkSearchHit(
                AssetId,
                "Book",
                EBookFormat.Epub,
                content.LongLength,
                Convert.ToHexString(SHA256.HashData(content)),
                bookmark,
                BookTitleMatch: false,
                BookmarkLabelMatch: true);
            return new SelectionPreviewFixture(
                root,
                lease,
                readUse,
                [.. leases],
                [.. readUses],
                previewResolver,
                bookmarkStore,
                service,
                expected);
        }
        catch
        {
            Directory.Delete(root, recursive: true);
            throw;
        }
    }

    private static string ChapterWithTwoDuplicateParagraphs(
        string secondPrefix = "Second paragraph. ") =>
        "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>" +
        "<p>First paragraph. repeat this exact phrase. A.</p>" +
        "<p>" +
        secondPrefix +
        "repeat this exact phrase. B.</p>" +
        "</body></html>";

    private static byte[] PrependCanonicalMimetypeHeader(
        byte[] archiveBytes)
    {
        ReadOnlySpan<byte> mimetype = "application/epub+zip"u8;
        ReadOnlySpan<byte> mimetypeName = "mimetype"u8;
        const int localHeaderSize = 30;
        const int prefixedLength =
            localHeaderSize + 8 + 20;

        int sourceEndOfCentralDirectory =
            FindEndOfCentralDirectory(archiveBytes);
        int sourceCentralOffset = checked((int)
            BinaryPrimitives.ReadUInt32LittleEndian(
                archiveBytes.AsSpan(
                    sourceEndOfCentralDirectory + 16,
                    4)));

        var result = new byte[checked(prefixedLength + archiveBytes.Length)];
        Span<byte> localHeader = result.AsSpan(0, prefixedLength);
        BinaryPrimitives.WriteUInt32LittleEndian(
            localHeader[0..4],
            0x04034b50);
        BinaryPrimitives.WriteUInt16LittleEndian(
            localHeader[4..6],
            20);
        BinaryPrimitives.WriteUInt32LittleEndian(
            localHeader[14..18],
            ComputeCrc32(mimetype));
        BinaryPrimitives.WriteUInt32LittleEndian(
            localHeader[18..22],
            20);
        BinaryPrimitives.WriteUInt32LittleEndian(
            localHeader[22..26],
            20);
        BinaryPrimitives.WriteUInt16LittleEndian(
            localHeader[26..28],
            8);
        mimetypeName.CopyTo(localHeader[localHeaderSize..]);
        mimetype.CopyTo(
            localHeader[(localHeaderSize + mimetypeName.Length)..]);
        archiveBytes.CopyTo(result, prefixedLength);

        int endOfCentralDirectory =
            sourceEndOfCentralDirectory + prefixedLength;
        int centralOffset = sourceCentralOffset + prefixedLength;
        BinaryPrimitives.WriteUInt32LittleEndian(
            result.AsSpan(endOfCentralDirectory + 16, 4),
            checked((uint)centralOffset));
        ushort entryCount = BinaryPrimitives.ReadUInt16LittleEndian(
            result.AsSpan(endOfCentralDirectory + 10, 2));
        int cursor = centralOffset;
        for (int index = 0; index < entryCount; index += 1)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(
                    result.AsSpan(cursor, 4)) != 0x02014b50)
            {
                throw new InvalidDataException(
                    "fixture central directory is malformed");
            }
            uint sourceLocalOffset =
                BinaryPrimitives.ReadUInt32LittleEndian(
                    result.AsSpan(cursor + 42, 4));
            BinaryPrimitives.WriteUInt32LittleEndian(
                result.AsSpan(cursor + 42, 4),
                checked((uint)(sourceLocalOffset + prefixedLength)));
            ushort nameLength =
                BinaryPrimitives.ReadUInt16LittleEndian(
                    result.AsSpan(cursor + 28, 2));
            ushort extraLength =
                BinaryPrimitives.ReadUInt16LittleEndian(
                    result.AsSpan(cursor + 30, 2));
            ushort commentLength =
                BinaryPrimitives.ReadUInt16LittleEndian(
                    result.AsSpan(cursor + 32, 2));
            cursor = checked(
                cursor + 46 + nameLength + extraLength + commentLength);
        }
        return result;
    }

    private static int FindEndOfCentralDirectory(
        ReadOnlySpan<byte> bytes)
    {
        const int endOfCentralDirectorySize = 22;
        for (int index = bytes.Length - endOfCentralDirectorySize;
             index >= 0;
             index -= 1)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(
                    bytes.Slice(index, 4)) != 0x06054b50)
            {
                continue;
            }
            ushort commentLength =
                BinaryPrimitives.ReadUInt16LittleEndian(
                    bytes.Slice(index + 20, 2));
            if (index + endOfCentralDirectorySize + commentLength
                == bytes.Length)
            {
                return index;
            }
        }
        throw new InvalidDataException(
            "fixture end-of-central-directory is missing");
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = uint.MaxValue;
        foreach (byte value in bytes)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit += 1)
            {
                crc = (crc >> 1)
                    ^ (0xEDB88320u & (uint)-(int)(crc & 1));
            }
        }
        return ~crc;
    }

    private static byte[] PlainZipBytes()
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(
                   output,
                   ZipArchiveMode.Create,
                   leaveOpen: true))
        {
            WriteZipEntry(
                archive,
                "chapter.xhtml",
                "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>zip</body></html>");
        }
        return output.ToArray();
    }

    private static void WriteZipEntry(
        ZipArchive archive,
        string name,
        string text,
        CompressionLevel compressionLevel = CompressionLevel.Optimal)
    {
        ZipArchiveEntry entry = archive.CreateEntry(
            name,
            compressionLevel);
        using Stream stream = entry.Open();
        using var writer = new StreamWriter(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            bufferSize: 1024,
            leaveOpen: true);
        writer.Write(text);
    }

    private static LibraryAssetDetailsDto Details(
        string path,
        byte[] content,
        long metadataVersion = 7,
        string? sha256 = null,
        long? size = null,
        string actualFilename = Filename,
        string relativePath = Filename) =>
        new(
            new LibraryAssetDto(
                AssetId,
                actualFilename,
                "Book",
                MediaKind.EBook,
                DateTimeOffset.UnixEpoch,
                metadataVersion,
                HasCustomDisplayName: true,
                RelativePath: relativePath,
                Availability: LibraryAssetAvailability.Available,
                EntryKind: LibraryAssetEntryKind.File,
                LifecycleVersion: 1,
                LifecycleState: LibraryLifecycleState.Active,
                StorageRoot: LibraryStorageRoot.Library),
            new MetadataDocument(
                new MetadataOwner(
                    MetadataOwnerKind.MediaAsset,
                    AssetId),
                "Book",
                [],
                null,
                [],
                metadataVersion),
            size ?? content.LongLength,
            sha256
                ?? Convert.ToHexString(
                    SHA256.HashData(content)));

    private static byte[] PdfBytes(string body) =>
        System.Text.Encoding.ASCII.GetBytes(
            "%PDF-1.7\n" + body + "\n%%EOF\n");

    private sealed class SelectionPreviewFixture(
        string root,
        TestLease lease,
        TestReadUse readUse,
        IReadOnlyList<TestLease> leases,
        IReadOnlyList<TestReadUse> readUses,
        TestPreviewResolver previewResolver,
        TestBookmarkStore bookmarkStore,
        EBookReaderService service,
        EBookReaderBookmarkSearchHit expected) : IAsyncDisposable
    {
        public TestLease Lease { get; } = lease;

        public TestReadUse ReadUse { get; } = readUse;

        public IReadOnlyList<TestLease> Leases { get; } = leases;

        public IReadOnlyList<TestReadUse> ReadUses { get; } = readUses;

        public TestPreviewResolver PreviewResolver { get; } =
            previewResolver;

        public TestBookmarkStore BookmarkStore { get; } = bookmarkStore;

        public EBookReaderService Service { get; } = service;

        public EBookReaderBookmarkSearchHit Expected { get; } = expected;

        public ValueTask DisposeAsync()
        {
            Directory.Delete(root, recursive: true);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class EpubSessionFixture(
        string root,
        TestLease lease,
        EBookReaderSession session,
        EBookReaderService service) : IAsyncDisposable
    {
        public EBookReaderSession Session { get; } = session;

        public EBookReaderService Service { get; } = service;

        public TestLease Lease { get; } = lease;

        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class TestBookmarkStore(
        IReadOnlyList<EBookReaderBookmark> bookmarks)
        : IEBookReaderBookmarkStore
    {
        public int ListCalls { get; private set; }

        public Action<int>? AfterList { get; init; }

        public Task<IReadOnlyList<EBookReaderBookmark>> ListAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ListCalls += 1;
            Assert.Equal(AssetId, assetId);
            Assert.True(sourceLength > 0);
            Assert.Equal(64, sourceSha256.Length);
            Assert.Equal(EBookFormat.Epub, format);
            AfterList?.Invoke(ListCalls);
            return Task.FromResult(bookmarks);
        }

        public Task<EBookReaderBookmarkAddResult> AddAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            int positionIndex0,
            int positionCount,
            string label,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<EBookReaderBookmarkAddResult> AddSelectionAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            int positionIndex0,
            int positionCount,
            string label,
            EBookReaderBookmarkSelection selection,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<EBookReaderBookmarkRenameResult> RenameAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            Guid bookmarkId,
            int expectedPositionIndex0,
            int expectedPositionCount,
            string expectedLabel,
            string label,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<EBookReaderBookmarkRenameResult>
            RenameWithSelectionAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            Guid bookmarkId,
            int expectedPositionIndex0,
            int expectedPositionCount,
            EBookReaderBookmarkSelection? expectedSelection,
            string expectedLabel,
            string label,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<EBookReaderBookmarkDeleteResult>
            DeleteWithSelectionAsync(
            Guid assetId,
            long sourceLength,
            string sourceSha256,
            EBookFormat format,
            Guid bookmarkId,
            int expectedPositionIndex0,
            int expectedPositionCount,
            EBookReaderBookmarkSelection? expectedSelection,
            string expectedLabel,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class TestLibrary(
        Func<LibraryAssetDetailsDto?> getDetails) : ILibraryQueryService
    {
        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<LibraryAssetDto>>([]);

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                assetId == AssetId ? getDetails() : null);
        }
    }

    private sealed class TestPreviewResolver(
        params TestLease[] leases) : IMediaPreviewResolver
    {
        private int _nextLease;

        public int ResolveCalls { get; private set; }

        public Task<PreviewDescriptor> ResolveAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken) =>
            Task.FromResult(CurrentLease.Descriptor);

        public Task<IPreviewReadLease> ResolveWithReadUseAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            return ResolveForEBookReaderAsync(
                owner,
                cancellationToken);
        }

        public Task<IPreviewReadLease> ResolveForEBookReaderAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            ResolveCalls += 1;
            Assert.Equal(
                new MetadataOwner(
                    MetadataOwnerKind.MediaAsset,
                    AssetId),
                owner);
            return Task.FromResult<IPreviewReadLease>(CurrentLease);
        }

        private TestLease CurrentLease =>
            leases.Length == 0
                ? throw new InvalidOperationException(
                    "fixture lease is unavailable")
                : leases[Math.Min(_nextLease++, leases.Length - 1)];
    }

    private sealed class TestPathIdentityComparer(
        bool accepted = true) : ILibraryPathIdentityComparer
    {
        public int Calls { get; private set; }

        public ValueTask<LibraryPathIdentityResult> CompareDirectChildAsync(
            string libraryDirectory,
            string candidatePath,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            string canonical = Path.GetFullPath(candidatePath);
            return ValueTask.FromResult(
                new LibraryPathIdentityResult(
                    accepted,
                    Path.GetFileName(canonical),
                    accepted ? null : "fixture.outside_root",
                    accepted ? canonical : null));
        }
    }

    private sealed class TestFileVerifier(
        bool reject = false) : IEBookReaderFileVerifier
    {
        public int Calls { get; private set; }

        public string? ExpectedPath { get; private set; }

        public void EnsureExactRegularFile(
            FileStream stream,
            string expectedCanonicalPath)
        {
            Calls++;
            if (Calls == 1 && stream.Position != 0)
            {
                throw new InvalidOperationException(
                    "fixture handle position changed");
            }
            ExpectedPath = expectedCanonicalPath;
            if (reject)
                throw new IOException("fixture handle mismatch");
        }
    }

    private sealed class TestLease(
        string path,
        TestReadUse readUse,
        Guid? descriptorAssetId = null,
        int failuresRemaining = 0,
        string normalizedRelativePath = NormalizedFilename,
        int? failEnsureCall = null,
        Task? disposeGate = null)
        : IPreviewReadLease
    {
        private int _failuresRemaining = failuresRemaining;

        public int DisposeCalls { get; private set; }

        public TaskCompletionSource DisposeStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int EnsureCalls { get; private set; }

        public bool ReadUseDisposed { get; private set; }

        public PreviewDescriptor Descriptor { get; } = new(
            MediaKind.EBook,
            path,
            true,
            descriptorAssetId ?? AssetId,
            normalizedRelativePath);

        public ILibraryLifecycleReadUse ReadUse { get; } = readUse;

        public void EnsureActive()
        {
            EnsureCalls++;
            if (EnsureCalls == failEnsureCall)
                throw new InvalidOperationException(
                    "fixture final lease check");
            if (ReadUseDisposed)
                throw new ObjectDisposedException(nameof(TestLease));
            ReadUse.EnsureActive();
        }

        public async ValueTask DisposeAsync()
        {
            DisposeStarted.TrySetResult();
            DisposeCalls++;
            if (disposeGate is not null)
                await disposeGate;
            if (_failuresRemaining-- > 0)
                throw new IOException("fixture close failure");
            await ReadUse.DisposeAsync();
            ReadUseDisposed = true;
        }
    }

    private sealed class TestReadUse(
        string libraryRoot,
        string normalizedRelativePath = NormalizedFilename)
        : ILibraryLifecycleReadUse
    {
        private bool _disposed;

        public int DisposeCalls { get; private set; }

        public LibraryLifecycleHostScope Scope { get; } = new(
            SpaceIdentityState.Assigned,
            new SpaceId(EBookReaderServiceTests.SpaceId),
            SessionEpoch);

        public Guid? AssetId => EBookReaderServiceTests.AssetId;

        public string? NormalizedRelativePath { get; } =
            normalizedRelativePath;

        public RootIdentitySnapshot DataRoot { get; } =
            Snapshot(libraryRoot);

        public RootIdentitySnapshot? LibraryRoot => DataRoot;

        public string DatabasePath { get; } =
            Path.Combine(libraryRoot, "fixture.db");

        public void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        public ValueTask DisposeAsync()
        {
            if (_disposed)
                return ValueTask.CompletedTask;
            _disposed = true;
            DisposeCalls++;
            return ValueTask.CompletedTask;
        }

        private static RootIdentitySnapshot Snapshot(string path) =>
            new(
                new RootIdentity(
                    1,
                    new string('A', 32)),
                Path.GetFullPath(path),
                [],
                ancestryVerified: true);
    }
}
