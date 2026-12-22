using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace TraceFold.Media.Infrastructure.Tests.Comics;

internal static class ComicFixtures
{
    public static string WorkspaceRoot()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, ".git"))
            && !File.Exists(Path.Combine(root.FullName, ".git"))) root = root.Parent;
        if (root is null) throw new InvalidOperationException("fixture.tracefold_workspace_required");
        return root.FullName;
    }
    public static string DirectoryPath() => Directory.CreateDirectory(Path.Combine(WorkspaceRoot(), "artifacts", "evidence", "comic-fixtures",
            Guid.NewGuid().ToString("N"))).FullName;
    public static async Task<(string Path, string Sha, long Length)> ArchiveAsync(
        IEnumerable<(string Name, byte[] Bytes)> members, CancellationToken cancellationToken)
    {
        string path = Path.Combine(DirectoryPath(), "fixture.cbz");
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8))
        {
            foreach ((string name, byte[] bytes) in members)
            {
                ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                using Stream output = entry.Open(); output.Write(bytes);
            }
        }
        byte[] payload = memory.ToArray();
        await File.WriteAllBytesAsync(path, payload, cancellationToken);
        return (path, Convert.ToHexString(SHA256.HashData(payload)), payload.LongLength);
    }
    public static byte[] Png(int width = 1, int height = 1)
    {
        using var output = new MemoryStream(); output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        byte[] header = new byte[13]; BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height); header[8] = 8; header[9] = 6;
        Chunk(output, "IHDR", header);
        using var encoded = new MemoryStream();
        using (var zlib = new ZLibStream(encoded, CompressionLevel.Fastest, leaveOpen: true))
            zlib.Write(new byte[] { 0, 0, 0, 0, 255 });
        Chunk(output, "IDAT", encoded.ToArray()); Chunk(output, "IEND", []); return output.ToArray();
    }
    private static void Chunk(Stream output, string kind, byte[] data)
    {
        byte[] type = Encoding.ASCII.GetBytes(kind), word = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length); output.Write(word); output.Write(type); output.Write(data);
        uint crc = uint.MaxValue;
        foreach (byte value in type.Concat(data))
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320);
        }
        BinaryPrimitives.WriteUInt32BigEndian(word, ~crc); output.Write(word);
    }
}
