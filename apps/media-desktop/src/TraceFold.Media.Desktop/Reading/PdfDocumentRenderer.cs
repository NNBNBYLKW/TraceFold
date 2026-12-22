using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace TraceFold.Media.Desktop.Reading;

public interface IPdfDocumentRenderer
{
    Task<IRenderedPdfDocument> OpenAsync(
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken);
}

public interface IRenderedPdfDocument : IAsyncDisposable
{
    int PageCount { get; }

    Task<byte[]> RenderPagePngAsync(
        int pageIndex,
        CancellationToken cancellationToken);
}

public sealed class WindowsPdfDocumentRenderer : IPdfDocumentRenderer
{
    private const int MaximumRenderedPageWidth = 1600;
    private const int MaximumRenderedPageHeight = 2400;

    public async Task<IRenderedPdfDocument> OpenAsync(
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] bytes = content.ToArray();
        var source = new InMemoryRandomAccessStream();
        try
        {
            using (var writer = new DataWriter(source.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync().AsTask(cancellationToken);
                await writer.FlushAsync().AsTask(cancellationToken);
                writer.DetachStream();
            }
            source.Seek(0);
            PdfDocument document = await PdfDocument
                .LoadFromStreamAsync(source)
                .AsTask(cancellationToken);
            if (document.PageCount is 0 or > int.MaxValue)
            {
                throw new InvalidDataException(
                    "ebook.reader.invalid_page_count");
            }
            return new WindowsRenderedPdfDocument(
                document,
                source,
                checked((int)document.PageCount));
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    private sealed class WindowsRenderedPdfDocument : IRenderedPdfDocument
    {
        private PdfDocument? _document;
        private InMemoryRandomAccessStream? _source;
        private int _disposed;

        public WindowsRenderedPdfDocument(
            PdfDocument document,
            InMemoryRandomAccessStream source,
            int pageCount)
        {
            _document = document;
            _source = source;
            PageCount = pageCount;
        }

        public int PageCount { get; }

        public async Task<byte[]> RenderPagePngAsync(
            int pageIndex,
            CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(
                Volatile.Read(ref _disposed) != 0,
                this);
            cancellationToken.ThrowIfCancellationRequested();
            if ((uint)pageIndex >= (uint)PageCount)
                throw new ArgumentOutOfRangeException(nameof(pageIndex));

            PdfDocument document = _document
                ?? throw new ObjectDisposedException(GetType().Name);
            using PdfPage page = document.GetPage((uint)pageIndex);
            (uint width, uint height) = RenderDimensions(page.Size);
            using var output = new InMemoryRandomAccessStream();
            var options = new PdfPageRenderOptions
            {
                BackgroundColor = Color.FromArgb(255, 255, 255, 255),
                BitmapEncoderId = BitmapEncoder.PngEncoderId,
                DestinationWidth = width,
                DestinationHeight = height
            };
            await page.RenderToStreamAsync(output, options)
                .AsTask(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            byte[] png = await ReadAllAsync(
                output,
                cancellationToken);
            if (!png.AsSpan().StartsWith(PngSignature))
            {
                throw new InvalidDataException(
                    "ebook.reader.invalid_rendered_page");
            }
            return png;
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return ValueTask.CompletedTask;

            // Windows SDK 10.0.26100.38 projects PdfDocument without
            // IDisposable or IClosable. Drop both owned references and close
            // the retained input stream; native object release remains GC-owned.
            _ = Interlocked.Exchange(ref _document, null);
            InMemoryRandomAccessStream? source =
                Interlocked.Exchange(ref _source, null);
            source?.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private static (uint Width, uint Height) RenderDimensions(
        Windows.Foundation.Size source)
    {
        double sourceWidth = source.Width;
        double sourceHeight = source.Height;
        if (!double.IsFinite(sourceWidth)
            || !double.IsFinite(sourceHeight)
            || sourceWidth <= 0
            || sourceHeight <= 0)
        {
            throw new InvalidDataException(
                "ebook.reader.invalid_page_size");
        }

        double scale = Math.Min(
            Math.Min(MaximumRenderedPageWidth / sourceWidth,
                MaximumRenderedPageHeight / sourceHeight),
            2d);
        double width = Math.Clamp(
            Math.Ceiling(sourceWidth * scale),
            1,
            MaximumRenderedPageWidth);
        double height = Math.Clamp(
            Math.Ceiling(sourceHeight * scale),
            1,
            MaximumRenderedPageHeight);
        return (
            checked((uint)width),
            checked((uint)height));
    }

    private static async Task<byte[]> ReadAllAsync(
        InMemoryRandomAccessStream source,
        CancellationToken cancellationToken)
    {
        uint size = checked((uint)source.Size);
        if (size == 0 || size > int.MaxValue)
            throw new InvalidDataException(
                "ebook.reader.invalid_rendered_page");

        source.Seek(0);
        using var reader = new DataReader(
            source.GetInputStreamAt(0));
        await reader.LoadAsync(size).AsTask(cancellationToken);
        byte[] bytes = GC.AllocateUninitializedArray<byte>(
            checked((int)size));
        reader.ReadBytes(bytes);
        reader.DetachStream();
        return bytes;
    }

    private static ReadOnlySpan<byte> PngSignature =>
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
}
