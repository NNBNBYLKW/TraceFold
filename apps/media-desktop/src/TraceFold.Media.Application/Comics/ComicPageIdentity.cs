using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace TraceFold.Media.Application.Comics;

public static class ComicPageIdentity
{
    /// <summary>Versioned source identity; never display order, current page number or library path.</summary>
    public static Guid Create(string sourceSha256, int entryIndex, string entryName)
    {
        if (entryIndex < 0) throw new ArgumentOutOfRangeException(nameof(entryIndex));
        byte[] name = new UTF8Encoding(false, true).GetBytes(entryName);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("tracefold.cbz.page.v1\n"u8);
        hash.AppendData(Encoding.ASCII.GetBytes(ComicArchiveManifest.RequireSha256(sourceSha256)));
        Span<byte> integers = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(integers, entryIndex);
        BinaryPrimitives.WriteInt32BigEndian(integers[4..], name.Length);
        hash.AppendData(integers);
        hash.AppendData(name);
        Guid id = Guid.ParseExact(Convert.ToHexString(hash.GetHashAndReset().AsSpan(0, 16)), "N");
        return id != Guid.Empty ? id : throw new ComicException(ComicErrorCode.ManifestInvalid);
    }
}
