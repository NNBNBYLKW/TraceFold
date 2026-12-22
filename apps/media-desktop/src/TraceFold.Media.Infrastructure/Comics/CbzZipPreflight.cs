using System.Buffers.Binary;
using System.Text;
using TraceFold.Media.Application.Comics;

namespace TraceFold.Media.Infrastructure.Comics;

internal sealed record CbzZipMember(string Name, long Length, long CompressedLength, uint Crc32, uint DosLastWrite);

/// <summary>Bounds central metadata before ZipArchive materializes its Entries collection.</summary>
internal static class CbzZipPreflight
{
    public static async Task<IReadOnlyList<CbzZipMember>> ReadAsync(FileStream file,
        CbzReadLimits limits, CancellationToken cancellationToken)
    {
        int tailLength = (int)Math.Min(file.Length, 22 + 65535);
        byte[] tail = new byte[tailLength];
        file.Position = file.Length - tailLength;
        await file.ReadExactlyAsync(tail, cancellationToken);
        int eocd = -1;
        for (int index = tail.Length - 22; index >= 0; index--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (U32(tail, index) != 0x06054b50) continue;
            // BCL selects the last signature. Never skip an invalid later EOCD
            // and validate a different directory that BCL would not consume.
            if (index + 22 + U16(tail, index + 20) != tail.Length)
                throw new ComicException(ComicErrorCode.ArchiveInvalid);
            eocd = index; break;
        }
        if (eocd < 0) throw new ComicException(ComicErrorCode.ArchiveInvalid);
        int count = U16(tail, eocd + 10);
        uint centralSize = U32(tail, eocd + 12), centralOffset = U32(tail, eocd + 16);
        long eocdPosition = file.Length - tailLength + eocd;
        if (U16(tail, eocd + 4) != 0 || U16(tail, eocd + 6) != 0
            || U16(tail, eocd + 8) != count || count == ushort.MaxValue
            || centralSize == uint.MaxValue || centralOffset == uint.MaxValue)
            throw new ComicException(ComicErrorCode.ArchiveUnsupported);
        if (count > limits.MaximumEntries || centralSize > limits.MaximumCentralDirectoryBytes)
            throw new ComicException(ComicErrorCode.ArchiveLimit);
        if ((long)centralOffset + centralSize != eocdPosition)
            throw new ComicException(ComicErrorCode.ArchiveInvalid);

        var members = new List<CbzZipMember>(count);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ranges = new List<(long Start, long End)>(count);
        var utf8 = new UTF8Encoding(false, true);
        byte[] header = new byte[46], local = new byte[30];
        long next = centralOffset, total = 0;
        for (int index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (next + header.Length > eocdPosition) throw new ComicException(ComicErrorCode.ArchiveInvalid);
            file.Position = next;
            await file.ReadExactlyAsync(header, cancellationToken);
            if (U32(header, 0) != 0x02014b50) throw new ComicException(ComicErrorCode.ArchiveInvalid);
            ushort flags = U16(header, 8), method = U16(header, 10);
            uint dosLastWrite = U32(header, 12);
            uint crc = U32(header, 16), compressed = U32(header, 20), length = U32(header, 24);
            int nameLength = U16(header, 28), extraLength = U16(header, 30), commentLength = U16(header, 32);
            uint offset = U32(header, 42), attributes = U32(header, 38);
            next += 46L + nameLength + extraLength + commentLength;
            if (next > eocdPosition || nameLength == 0) throw new ComicException(ComicErrorCode.ArchiveInvalid);
            if ((flags & 0x0041) != 0 || method is not (0 or 8) || U16(header, 34) != 0
                || length == uint.MaxValue || compressed == uint.MaxValue || offset == uint.MaxValue)
                throw new ComicException(ComicErrorCode.ArchiveUnsupported);
            if (nameLength > limits.MaximumMemberNameBytes) throw new ComicException(ComicErrorCode.ArchiveLimit);
            byte[] nameBytes = new byte[nameLength], extra = new byte[extraLength];
            await file.ReadExactlyAsync(nameBytes, cancellationToken);
            await file.ReadExactlyAsync(extra, cancellationToken);
            CheckExtra(extra);
            string name;
            try { name = utf8.GetString(nameBytes); }
            catch (DecoderFallbackException error) { throw new ComicException(ComicErrorCode.MemberPathInvalid, error); }
            string key = ValidateName(name);
            if (!names.Add(key)) throw new ComicException(ComicErrorCode.MemberAmbiguous);
            if (((attributes >> 16) & 0xf000) == 0xa000 || (attributes & 0x400) != 0)
                throw new ComicException(ComicErrorCode.MemberPathInvalid);
            total = checked(total + length);
            bool directory = name.EndsWith('/');
            if (total > limits.MaximumTotalUncompressedBytes
                || (length > 0 && (compressed == 0 || length > (long)compressed * limits.MaximumCompressionRatio)))
                throw new ComicException(ComicErrorCode.ArchiveLimit);
            if (directory && length != 0) throw new ComicException(ComicErrorCode.ArchiveInvalid);
            if (method == 0 && length != compressed) throw new ComicException(ComicErrorCode.ArchiveInvalid);
            if ((long)offset + local.Length > centralOffset) throw new ComicException(ComicErrorCode.ArchiveInvalid);
            file.Position = offset;
            await file.ReadExactlyAsync(local, cancellationToken);
            if (U32(local, 0) != 0x04034b50 || U16(local, 6) != flags || U16(local, 8) != method
                || U16(local, 26) != nameLength)
                throw new ComicException(ComicErrorCode.ArchiveInvalid);
            byte[] localName = new byte[nameLength], localExtra = new byte[U16(local, 28)];
            long dataStart = (long)offset + local.Length + localName.Length + localExtra.Length;
            long dataEnd = dataStart + compressed;
            if (dataEnd > centralOffset) throw new ComicException(ComicErrorCode.ArchiveInvalid);
            await file.ReadExactlyAsync(localName, cancellationToken);
            await file.ReadExactlyAsync(localExtra, cancellationToken);
            CheckExtra(localExtra);
            if (!nameBytes.AsSpan().SequenceEqual(localName)) throw new ComicException(ComicErrorCode.ArchiveInvalid);
            if ((flags & 8) == 0)
            {
                if (U32(local, 14) != crc || U32(local, 18) != compressed || U32(local, 22) != length)
                    throw new ComicException(ComicErrorCode.ArchiveInvalid);
            }
            else
            {
                file.Position = dataEnd;
                int available = (int)Math.Min(16, centralOffset - dataEnd);
                byte[] descriptor = new byte[available];
                await file.ReadExactlyAsync(descriptor, cancellationToken);
                bool unsigned = available >= 12 && MatchesDescriptor(descriptor, 0, crc, compressed, length);
                bool signed = available >= 16 && U32(descriptor, 0) == 0x08074b50
                    && MatchesDescriptor(descriptor, 4, crc, compressed, length);
                if (unsigned == signed) throw new ComicException(ComicErrorCode.ArchiveInvalid);
                dataEnd += signed ? 16 : 12;
            }
            ranges.Add((offset, dataEnd));
            members.Add(new(name, length, compressed, crc, dosLastWrite));
        }
        if (next != eocdPosition) throw new ComicException(ComicErrorCode.ArchiveInvalid);
        ranges.Sort((left, right) => left.Start.CompareTo(right.Start));
        if (ranges.Count > 0 && ranges[0].Start != 0) throw new ComicException(ComicErrorCode.ArchiveUnsupported);
        for (int index = 1; index < ranges.Count; index++)
            if (ranges[index].Start < ranges[index - 1].End) throw new ComicException(ComicErrorCode.ArchiveInvalid);
        return members;
    }

    private static bool MatchesDescriptor(byte[] data, int offset, uint crc, uint compressed, uint length) =>
        U32(data, offset) == crc && U32(data, offset + 4) == compressed && U32(data, offset + 8) == length;
    private static void CheckExtra(byte[] extra)
    {
        int index = 0;
        while (index < extra.Length)
        {
            if (index + 4 > extra.Length) throw new ComicException(ComicErrorCode.ArchiveInvalid);
            if (U16(extra, index) == 1) throw new ComicException(ComicErrorCode.ArchiveUnsupported);
            index += 4 + U16(extra, index + 2);
            if (index > extra.Length) throw new ComicException(ComicErrorCode.ArchiveInvalid);
        }
    }
    private static string ValidateName(string name)
    {
        if (name.Length == 0 || name[0] == '/' || name.Contains('\\')
            || name.Any(character => char.IsControl(character) || ":*?<>|".Contains(character)))
            throw new ComicException(ComicErrorCode.MemberPathInvalid);
        string value = name.EndsWith('/') ? name[..^1] : name;
        if (value.Split('/').Any(part => part.Length == 0 || part is "." or ".."
            || part.EndsWith('.') || part.EndsWith(' '))) throw new ComicException(ComicErrorCode.MemberPathInvalid);
        return value.Normalize(NormalizationForm.FormC);
    }
    private static ushort U16(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset, 2));
    private static uint U32(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset, 4));
}
