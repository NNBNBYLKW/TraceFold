using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace TraceFold.Media.Application.Comics;

/// <summary>Directory-only v1 identity. CBZ v1 ids and hashing are deliberately untouched.</summary>
public static class ComicDirectoryIdentity
{
    public static string RequireRelativePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path[0] == '/' || path.Contains('\\')
            || path.Any(character => char.IsControl(character) || ":*?<>|".Contains(character))
            || path.Split('/').Any(part => part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ')))
            throw new ComicException(ComicErrorCode.MemberPathInvalid);
        _ = new UTF8Encoding(false, true).GetByteCount(path);
        return path;
    }

    public static Guid PageId(string relativePath, string actualContentSha256)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("tracefold.comic.directory.page.v1\n"u8);
        AppendName(hash, RequireRelativePath(relativePath));
        hash.AppendData(Convert.FromHexString(ComicArchiveManifest.RequireSha256(actualContentSha256)));
        Guid id = Guid.ParseExact(Convert.ToHexString(hash.GetHashAndReset().AsSpan(0, 16)), "N");
        return id == Guid.Empty ? throw new ComicException(ComicErrorCode.ManifestInvalid) : id;
    }

    public static string InventorySha256(IEnumerable<ComicDirectoryFile> files, IEnumerable<string> directories,
        IEnumerable<string> importOrder)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("tracefold.comic.directory.inventory.v1\n"u8);
        foreach (string directory in directories.OrderBy(value => value, StringComparer.Ordinal))
        { hash.AppendData("D"u8); AppendName(hash, RequireRelativePath(directory)); }
        Span<byte> length = stackalloc byte[8];
        foreach (ComicDirectoryFile file in files.OrderBy(value => value.RelativePath, StringComparer.Ordinal))
        {
            hash.AppendData("F"u8); AppendName(hash, RequireRelativePath(file.RelativePath));
            BinaryPrimitives.WriteInt64BigEndian(length, file.ContentLength);
            hash.AppendData(length); hash.AppendData(Convert.FromHexString(ComicArchiveManifest.RequireSha256(file.ContentSha256)));
        }
        foreach (string page in importOrder) { hash.AppendData("O"u8); AppendName(hash, RequireRelativePath(page)); }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    private static void AppendName(IncrementalHash hash, string name)
    {
        byte[] bytes = new UTF8Encoding(false, true).GetBytes(name);
        Span<byte> length = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);
        hash.AppendData(length); hash.AppendData(bytes);
    }
}
