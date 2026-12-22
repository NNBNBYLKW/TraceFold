using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Reading;

public sealed class EBookReaderProductionWiringTests
{
    private static readonly Guid AssetId =
        Guid.Parse("91919191-9191-9191-9191-919191919191");
    private static readonly Guid SpaceId =
        Guid.Parse("92929292-9292-9292-9292-929292929292");
    private static readonly Guid SessionEpoch =
        Guid.Parse("93939393-9393-9393-9393-939393939393");

    [Theory]
    [InlineData(EBookFormat.Pdf, "book.pdf")]
    [InlineData(EBookFormat.Epub, "book.epub")]
    public async Task Reader_channel_is_reachable_while_generic_preview_rejects_ebook(
        EBookFormat format,
        string filename)
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-wiring-").FullName;
        try
        {
            byte[] content = format == EBookFormat.Pdf
                ? Encoding.ASCII.GetBytes(
                    "%PDF-1.7\nwiring\n%%EOF\n")
                : EpubBytes();
            string path = Path.Combine(root, filename);
            await File.WriteAllBytesAsync(
                path,
                content,
                TestContext.Current.CancellationToken);
            var store = new TestPreviewPathStore(
                new PreviewPathRecord(
                    MediaKind.EBook,
                    path,
                    AssetId,
                    filename.ToUpperInvariant()));
            var mediaPreview = new MediaPreviewResolver(store);
            var operations = new MediaOperationCoordinator();
            var readUses = new List<TestReadUse>();
            var tracked = new TrackedMediaPreviewResolver(
                mediaPreview,
                operations.Begin,
                (assetId, cancellationToken) =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Assert.Equal(AssetId, assetId);
                    var readUse = new TestReadUse(
                        root,
                        filename.ToUpperInvariant());
                    readUses.Add(readUse);
                    return ValueTask.FromResult<
                        ILibraryLifecycleReadUse>(readUse);
                });
            var owner = new MetadataOwner(
                MetadataOwnerKind.MediaAsset,
                AssetId);

            PreviewUnsupportedException previewRejection =
                await Assert.ThrowsAsync<PreviewUnsupportedException>(
                    () => tracked.ResolveAsync(
                        owner,
                        TestContext.Current.CancellationToken));
            Assert.Equal(
                "preview.ebook_unsupported",
                previewRejection.Code);

            LibraryAssetDetailsDto details = Details(
                filename,
                content);
            var service = new EBookReaderService(
                new TestLibrary(details),
                tracked,
                new Win32LibraryPathIdentityComparer(),
                new Win32EBookReaderFileVerifier());

            await using EBookReaderSession session =
                await service.OpenAsync(
                    new EBookReaderOpenRequest(
                        AssetId,
                        format,
                        7),
                    TestContext.Current.CancellationToken);

            Assert.Equal(format, session.Document.Format);
            Assert.Equal(AssetId, session.Document.AssetId);
            Assert.Equal(SpaceId, session.Document.SpaceId);
            if (format == EBookFormat.Epub)
            {
                Assert.Equal(
                    [
                        "OEBPS/chapter2.xhtml",
                        "OEBPS/chapter1.xhtml"
                    ],
                    session.SpineItems
                        .OrderBy((item) => item.SpineIndex0)
                        .Select((item) => item.ArchivePath)
                        .ToArray());
            }
            else
            {
                Assert.Empty(session.SpineItems);
            }

            await session.DisposeAsync();
            Assert.Single(readUses);
            Assert.True(readUses[0].Disposed);
            await tracked.DisposeAsync();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Reader_channel_rejects_non_ebook_and_releases_lease()
    {
        string root = Directory.CreateTempSubdirectory(
            "tracefold-ebook-reader-wiring-").FullName;
        try
        {
            string path = Path.Combine(root, "photo.png");
            await File.WriteAllBytesAsync(
                path,
                [1, 2, 3],
                TestContext.Current.CancellationToken);
            var store = new TestPreviewPathStore(
                new PreviewPathRecord(
                    MediaKind.Image,
                    path,
                    AssetId,
                    "PHOTO.PNG"));
            var mediaPreview = new MediaPreviewResolver(store);
            var operations = new MediaOperationCoordinator();
            var readUse = new TestReadUse(root, "PHOTO.PNG");
            var tracked = new TrackedMediaPreviewResolver(
                mediaPreview,
                operations.Begin,
                (_, cancellationToken) =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return ValueTask.FromResult<
                        ILibraryLifecycleReadUse>(readUse);
                });

            PreviewUnsupportedException exception =
                await Assert.ThrowsAsync<PreviewUnsupportedException>(
                    () => tracked.ResolveForEBookReaderAsync(
                        new MetadataOwner(
                            MetadataOwnerKind.MediaAsset,
                            AssetId),
                        TestContext.Current.CancellationToken));

            Assert.Equal(
                "preview.ebook_kind_required",
                exception.Code);
            Assert.True(readUse.Disposed);
            await tracked.DisposeAsync();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static LibraryAssetDetailsDto Details(
        string filename,
        byte[] content) =>
        new(
            new LibraryAssetDto(
                AssetId,
                filename,
                "Book",
                MediaKind.EBook,
                DateTimeOffset.UnixEpoch,
                7,
                HasCustomDisplayName: true,
                RelativePath: filename,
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
                7),
            content.LongLength,
            Convert.ToHexString(SHA256.HashData(content)));

    private static byte[] EpubBytes()
    {
        const string container =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<container xmlns=\"urn:oasis:names:tc:opendocument:xmlns:container\" version=\"1.0\">" +
            "<rootfiles><rootfile full-path=\"OEBPS/content.opf\" " +
            "media-type=\"application/oebps-package+xml\"/></rootfiles>" +
            "</container>";
        const string package =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\">" +
            "<manifest>" +
            "<item id=\"c2\" href=\"chapter2.xhtml\" media-type=\"application/xhtml+xml\"/>" +
            "<item id=\"c1\" href=\"chapter1.xhtml\" media-type=\"application/xhtml+xml\"/>" +
            "</manifest><spine><itemref idref=\"c2\"/><itemref idref=\"c1\"/></spine>" +
            "</package>";
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(
                   output,
                   ZipArchiveMode.Create,
                   leaveOpen: true))
        {
            WriteEntry(
                archive,
                "mimetype",
                "application/epub+zip",
                CompressionLevel.NoCompression);
            WriteEntry(
                archive,
                "META-INF/container.xml",
                container);
            WriteEntry(
                archive,
                "OEBPS/content.opf",
                package);
            WriteEntry(
                archive,
                "OEBPS/chapter1.xhtml",
                "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>zip-first</body></html>");
            WriteEntry(
                archive,
                "OEBPS/chapter2.xhtml",
                "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body>spine-first</body></html>");
        }
        return output.ToArray();
    }

    private static void WriteEntry(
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

    private sealed class TestPreviewPathStore(PreviewPathRecord record)
        : IPreviewPathStore
    {
        public Task<PreviewPathRecord?> FindAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<PreviewPathRecord?>(
                owner.Id == AssetId ? record : null);
        }
    }

    private sealed class TestLibrary(LibraryAssetDetailsDto details)
        : ILibraryQueryService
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
            return Task.FromResult<LibraryAssetDetailsDto?>(
                assetId == AssetId ? details : null);
        }
    }

    private sealed class TestReadUse(
        string libraryRoot,
        string normalizedRelativePath = "BOOK.PDF")
        : ILibraryLifecycleReadUse
    {
        public bool Disposed { get; private set; }

        public LibraryLifecycleHostScope Scope { get; } = new(
            SpaceIdentityState.Assigned,
            new SpaceId(SpaceId),
            SessionEpoch);

        public Guid? AssetId { get; } = EBookReaderProductionWiringTests.AssetId;

        public string? NormalizedRelativePath { get; } =
            normalizedRelativePath;

        public RootIdentitySnapshot DataRoot { get; } =
            Snapshot(libraryRoot);

        public RootIdentitySnapshot? LibraryRoot => DataRoot;

        public string DatabasePath { get; } =
            Path.Combine(libraryRoot, "fixture.db");

        public void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(Disposed, this);
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }

        private static RootIdentitySnapshot Snapshot(string path) =>
            new(
                new RootIdentity(1, new string('A', 32)),
                Path.GetFullPath(path),
                [],
                ancestryVerified: true);
    }
}
