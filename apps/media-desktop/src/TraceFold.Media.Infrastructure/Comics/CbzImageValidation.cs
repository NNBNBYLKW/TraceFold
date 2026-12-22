using System.Buffers;
using System.Buffers.Binary;
using TraceFold.Media.Application.Comics;

namespace TraceFold.Media.Infrastructure.Comics;

internal sealed class CbzHeaderBudget(CbzReadLimits limits)
{
    private int _used;
    public void Add(int count)
    {
        _used = checked(_used + count);
        if (_used > limits.MaximumTotalHeaderBytes) throw new ComicException(ComicErrorCode.ArchiveLimit);
    }
}

internal static class CbzImageValidation
{
    private static readonly uint[] CrcTable = CreateCrcTable();
    public static async Task<(int Width, int Height)> HeaderAsync(Stream stream, ComicImageFormat format,
        CbzReadLimits limits, CbzHeaderBudget budget, CancellationToken cancellationToken)
    {
        if (format == ComicImageFormat.Png)
        {
            byte[] header = new byte[33];
            await stream.ReadExactlyAsync(header, cancellationToken);
            budget.Add(header.Length);
            return PngHeader(header, limits, cancellationToken);
        }
        byte[] bytes = ArrayPool<byte>.Shared.Rent(limits.MaximumPageHeaderBytes);
        int filled = 0;
        try
        {
            async Task Ensure(int length)
            {
                if (length > limits.MaximumPageHeaderBytes) throw new ComicException(ComicErrorCode.ArchiveLimit);
                while (filled < length)
                {
                    int count = await stream.ReadAsync(bytes.AsMemory(filled,
                        Math.Min(512, limits.MaximumPageHeaderBytes - filled)), cancellationToken);
                    if (count == 0) throw new ComicException(ComicErrorCode.PageCorrupt);
                    filled += count;
                    budget.Add(count);
                }
            }
            await Ensure(2);
            if (bytes[0] != 0xff || bytes[1] != 0xd8) throw new ComicException(ComicErrorCode.PageCorrupt);
            int position = 2;
            for (int segments = 0; segments < 1024; segments++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Ensure(position + 2);
                if (bytes[position++] != 0xff) throw new ComicException(ComicErrorCode.PageCorrupt);
                int padding = 0;
                while (bytes[position] == 0xff)
                {
                    if (++padding > 256) throw new ComicException(ComicErrorCode.ArchiveLimit);
                    position++; await Ensure(position + 1);
                }
                int marker = bytes[position++];
                if (marker is 0 or 0xd8 or 0xd9 or 0xda || marker is >= 0xd0 and <= 0xd7)
                    throw new ComicException(ComicErrorCode.PageCorrupt);
                await Ensure(position + 2);
                int length = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(position, 2));
                if (length < 2) throw new ComicException(ComicErrorCode.PageCorrupt);
                await Ensure(checked(position + length));
                if (IsFrame(marker))
                {
                    if (marker is not (0xc0 or 0xc1 or 0xc2)) throw new ComicException(ComicErrorCode.PageUnsupported);
                    if (length < 8 || bytes[position + 2] != 8) throw new ComicException(ComicErrorCode.PageUnsupported);
                    int height = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(position + 3, 2));
                    int width = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(position + 5, 2));
                    int components = bytes[position + 7];
                    if (components is < 1 or > 4 || length != 8 + 3 * components)
                        throw new ComicException(ComicErrorCode.PageCorrupt);
                    CheckDimensions(width, height, limits);
                    return (width, height);
                }
                position += length;
            }
            throw new ComicException(ComicErrorCode.ArchiveLimit);
        }
        finally { ArrayPool<byte>.Shared.Return(bytes, clearArray: true); }
    }

    public static async Task ValidateAsync(byte[] data, ComicPageManifest page, CbzReadLimits limits,
        CancellationToken cancellationToken)
    {
        if (Crc32(data, cancellationToken) != page.Crc32) throw new ComicException(ComicErrorCode.PageCorrupt);
        await ValidateImageAsync(data, page.Format, page.Width, page.Height, limits, cancellationToken);
    }

    internal static async Task ValidateImageAsync(byte[] data, ComicImageFormat format, int expectedWidth,
        int expectedHeight, CbzReadLimits limits, CancellationToken cancellationToken)
    {
        using var memory = new MemoryStream(data, writable: false);
        (int width, int height) = await HeaderAsync(memory, format, limits, new(limits), cancellationToken);
        if (width != expectedWidth || height != expectedHeight) throw new ComicException(ComicErrorCode.PageCorrupt);
        if (format == ComicImageFormat.Png) ValidatePng(data, cancellationToken);
        else ValidateJpeg(data, cancellationToken);
    }

    private static (int Width, int Height) PngHeader(byte[] data, CbzReadLimits limits, CancellationToken token)
    {
        if (!data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            || BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8, 4)) != 13
            || !data.AsSpan(12, 4).SequenceEqual("IHDR"u8)
            || Crc32(data.AsSpan(12, 17), token) != BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(29, 4)))
            throw new ComicException(ComicErrorCode.PageCorrupt);
        uint width = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16, 4));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20, 4));
        if (width > int.MaxValue || height > int.MaxValue) throw new ComicException(ComicErrorCode.ArchiveLimit);
        CheckDimensions((int)width, (int)height, limits);
        byte depth = data[24], color = data[25];
        bool supported = color switch
        {
            0 => depth is 1 or 2 or 4 or 8 or 16,
            2 or 4 or 6 => depth is 8 or 16,
            3 => depth is 1 or 2 or 4 or 8,
            _ => false
        };
        if (!supported || data[26] != 0 || data[27] != 0 || data[28] > 1)
            throw new ComicException(ComicErrorCode.PageUnsupported);
        return ((int)width, (int)height);
    }

    private static void ValidatePng(byte[] bytes, CancellationToken token)
    {
        int position = 8, chunks = 0;
        bool dataSeen = false, dataEnded = false, palette = false;
        while (position < bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            if (++chunks > 4096) throw new ComicException(ComicErrorCode.ArchiveLimit);
            if (position + 12L > bytes.Length) throw new ComicException(ComicErrorCode.PageCorrupt);
            uint size = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position, 4));
            if (size > bytes.Length - position - 12L) throw new ComicException(ComicErrorCode.PageCorrupt);
            int length = (int)size;
            ReadOnlySpan<byte> type = bytes.AsSpan(position + 4, 4);
            if (Crc32(bytes.AsSpan(position + 4, length + 4), token)
                != BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position + length + 8, 4)))
                throw new ComicException(ComicErrorCode.PageCorrupt);
            if (type.SequenceEqual("IHDR"u8))
            { if (position != 8 || length != 13) throw new ComicException(ComicErrorCode.PageCorrupt); }
            else if (type.SequenceEqual("PLTE"u8))
            {
                if (dataSeen || palette || length is 0 or > 768 || length % 3 != 0)
                    throw new ComicException(ComicErrorCode.PageCorrupt);
                palette = true;
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                if (dataEnded || (bytes[25] == 3 && !palette)) throw new ComicException(ComicErrorCode.PageCorrupt);
                dataSeen = true;
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                if (!dataSeen || length != 0 || position + 12 != bytes.Length)
                    throw new ComicException(ComicErrorCode.PageCorrupt);
                return;
            }
            else
            {
                if (dataSeen) dataEnded = true;
                // Opaque compressed metadata and animation need separate decoder budgets.
                if (type.SequenceEqual("acTL"u8) || type.SequenceEqual("fcTL"u8) || type.SequenceEqual("fdAT"u8)
                    || type.SequenceEqual("iCCP"u8) || type.SequenceEqual("zTXt"u8) || type.SequenceEqual("iTXt"u8)
                    || (type[0] & 32) == 0) throw new ComicException(ComicErrorCode.PageUnsupported);
            }
            position += length + 12;
        }
        throw new ComicException(ComicErrorCode.PageCorrupt);
    }

    private static void ValidateJpeg(byte[] bytes, CancellationToken token)
    {
        int position = 2, segments = 0;
        bool frame = false, scan = false;
        while (position < bytes.Length)
        {
            token.ThrowIfCancellationRequested();
            if (++segments > 4096) throw new ComicException(ComicErrorCode.ArchiveLimit);
            if (bytes[position++] != 0xff) throw new ComicException(ComicErrorCode.PageCorrupt);
            while (position < bytes.Length && bytes[position] == 0xff) position++;
            if (position >= bytes.Length) throw new ComicException(ComicErrorCode.PageCorrupt);
            byte marker = bytes[position++];
            if (marker == 0xd9)
            {
                if (!frame || !scan || position != bytes.Length) throw new ComicException(ComicErrorCode.PageCorrupt);
                return;
            }
            if (marker is 0 or 0xd8 || marker is >= 0xd0 and <= 0xd7 || position + 2 > bytes.Length)
                throw new ComicException(ComicErrorCode.PageCorrupt);
            int length = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(position, 2));
            if (length < 2 || position + (long)length > bytes.Length) throw new ComicException(ComicErrorCode.PageCorrupt);
            if (IsFrame(marker))
            {
                if (frame || marker is not (0xc0 or 0xc1 or 0xc2)) throw new ComicException(ComicErrorCode.PageUnsupported);
                frame = true;
            }
            if (marker == 0xda)
            {
                if (!frame || length < 6 || bytes[position + 2] is < 1 or > 4
                    || length != 6 + 2 * bytes[position + 2]) throw new ComicException(ComicErrorCode.PageCorrupt);
                scan = true;
                position += length;
                while (position < bytes.Length)
                {
                    token.ThrowIfCancellationRequested();
                    int next = bytes.AsSpan(position).IndexOf((byte)0xff);
                    if (next < 0) throw new ComicException(ComicErrorCode.PageCorrupt);
                    position += next;
                    int code = position + 1;
                    while (code < bytes.Length && bytes[code] == 0xff) code++;
                    if (code >= bytes.Length) throw new ComicException(ComicErrorCode.PageCorrupt);
                    if (bytes[code] == 0 || bytes[code] is >= 0xd0 and <= 0xd7) { position = code + 1; continue; }
                    break;
                }
                continue;
            }
            position += length;
        }
        throw new ComicException(ComicErrorCode.PageCorrupt);
    }

    private static bool IsFrame(int marker) => marker is >= 0xc0 and <= 0xcf && marker is not (0xc4 or 0xc8 or 0xcc);
    private static void CheckDimensions(int width, int height, CbzReadLimits limits)
    {
        if (width <= 0 || height <= 0) throw new ComicException(ComicErrorCode.PageCorrupt);
        if (width > limits.MaximumDimension || height > limits.MaximumDimension || (long)width * height > limits.MaximumPixels)
            throw new ComicException(ComicErrorCode.ArchiveLimit);
    }
    internal static uint Crc32(ReadOnlySpan<byte> bytes, CancellationToken token)
    {
        uint crc = uint.MaxValue;
        for (int index = 0; index < bytes.Length; index++)
        {
            if ((index & 8191) == 0) token.ThrowIfCancellationRequested();
            crc = CrcTable[(int)((crc ^ bytes[index]) & 255)] ^ (crc >> 8);
        }
        return ~crc;
    }
    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            uint value = index;
            for (int bit = 0; bit < 8; bit++) value = (value >> 1) ^ ((value & 1) == 0 ? 0 : 0xedb88320);
            table[(int)index] = value;
        }
        return table;
    }
}
