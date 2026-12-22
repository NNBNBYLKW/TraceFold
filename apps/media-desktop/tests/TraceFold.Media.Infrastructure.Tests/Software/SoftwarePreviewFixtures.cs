using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Infrastructure.Tests.Support;

namespace TraceFold.Media.Infrastructure.Tests.Software;

/// <summary>
/// Code-only fixture construction. No fixture is created until a future test calls
/// one of these methods.
/// </summary>
internal static class SoftwarePreviewFixtures
{
    internal static readonly byte[] ExecutableBytes =
        Encoding.UTF8.GetBytes("MZ-TraceFold-software-preview-data-only");
    internal static readonly byte[] LibraryBytes =
        Encoding.UTF8.GetBytes("DLL-TraceFold-software-preview-data-only");
    internal static readonly byte[] DataBytes =
        Encoding.UTF8.GetBytes("TraceFold software preview data");
    internal static readonly byte[] PngBytes =
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00];

    internal static DirectoryFixture CreateDirectoryPackage(TestDirectory testRoot)
    {
        string root = System.IO.Path.Combine(testRoot.Path, "software-folder");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(System.IO.Path.Combine(root, "empty"));
        Directory.CreateDirectory(System.IO.Path.Combine(root, "nested", "deeper"));
        Write(System.IO.Path.Combine(root, "tool.exe"), ExecutableBytes);
        Write(System.IO.Path.Combine(root, "library.dll"), LibraryBytes);
        Write(System.IO.Path.Combine(root, "assets", "sample.png"), PngBytes);
        Write(System.IO.Path.Combine(root, "nested", "deeper", "values.dat"), DataBytes);
        return new DirectoryFixture(root);
    }

    internal static DirectoryFixture CreateEmptyDirectoryPackage(
        TestDirectory testRoot)
    {
        string root = System.IO.Path.Combine(testRoot.Path, "empty-software-folder");
        Directory.CreateDirectory(root);
        return new DirectoryFixture(root);
    }

    internal static DirectoryFixture CreateSmallFileDirectoryPackage(
        TestDirectory testRoot)
    {
        string root = System.IO.Path.Combine(testRoot.Path, "small-software-folder");
        Directory.CreateDirectory(root);
        Write(System.IO.Path.Combine(root, "empty.bin"), []);
        Write(System.IO.Path.Combine(root, "tiny.bin"), [1]);
        return new DirectoryFixture(root);
    }

    internal static ZipFixture CreateSmallFileZipPackage(TestDirectory testRoot)
    {
        return new ZipFixture(
            CreateNamedZip(
                testRoot,
                "small-files.zip",
                ("empty.bin", []),
                ("tiny.bin", [1])));
    }

    internal static ZipFixture CreateEmptyZipPackage(TestDirectory testRoot)
    {
        return new ZipFixture(
            CreateNamedZip(testRoot, "empty-package.zip"));
    }

    internal static ZipFixture CreateDirectoryOnlyZipPackage(
        TestDirectory testRoot)
    {
        string path = System.IO.Path.Combine(testRoot.Path, "directory-only.zip");
        using FileStream stream = new(
            path,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None);
        using var archive = new ZipArchive(
            stream,
            ZipArchiveMode.Create,
            leaveOpen: false,
            Encoding.UTF8);
        archive.CreateEntry("empty/");
        return new ZipFixture(path);
    }

    internal static ZipFixture CreateZipPackage(
        TestDirectory testRoot,
        string leafName = "software-package.zip",
        bool reverseOrder = false)
    {
        string path = System.IO.Path.Combine(testRoot.Path, leafName);
        using FileStream stream = new(
            path,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None);
        using var archive = new ZipArchive(
            stream,
            ZipArchiveMode.Create,
            leaveOpen: false,
            Encoding.UTF8);

        EntryDefinition[] entries =
        [
            new("tool.exe", ExecutableBytes),
            new("library.dll", LibraryBytes),
            new("assets/sample.png", PngBytes),
            new("nested/deeper/values.dat", DataBytes)
        ];
        IEnumerable<EntryDefinition> ordered = reverseOrder
            ? entries.Reverse()
            : entries;
        foreach (EntryDefinition entry in ordered)
        {
            ZipArchiveEntry zipEntry = archive.CreateEntry(
                entry.RelativePath,
                CompressionLevel.Optimal);
            using Stream output = zipEntry.Open();
            output.Write(entry.Bytes);
        }

        archive.CreateEntry("empty/");
        return new ZipFixture(path);
    }

    internal static UnsafeZipSet CreateUnsafeZipSet(TestDirectory testRoot)
    {
        return new UnsafeZipSet(
            CreateNamedZip(
                testRoot,
                "case-duplicate.zip",
                ("A.txt", DataBytes),
                ("a.txt", DataBytes)),
            CreateNamedZip(
                testRoot,
                "traversal.zip",
                ("../escape.txt", DataBytes)),
            CreateNamedZip(
                testRoot,
                "leading-root.zip",
                ("/absolute.txt", DataBytes)),
            CreateNamedZip(
                testRoot,
                "backslash.zip",
                (@"nested\entry.txt", DataBytes)),
            CreateNamedZip(
                testRoot,
                "ads.zip",
                ("visible.txt:hidden", DataBytes)),
            CreateNamedZip(
                testRoot,
                "windows-invalid.zip",
                ("CON", DataBytes),
                ("trailing-dot.", DataBytes),
                ("trailing-space ", DataBytes),
                ("question?.txt", DataBytes)),
            CreateTruncatedZip(testRoot));
    }

    internal static string CreateNamedZip(
        TestDirectory testRoot,
        string fileName,
        params (string Name, byte[] Bytes)[] entries)
    {
        string path = System.IO.Path.Combine(testRoot.Path, fileName);
        using FileStream stream = new(
            path,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None);
        using var archive = new ZipArchive(
            stream,
            ZipArchiveMode.Create,
            leaveOpen: false,
            Encoding.UTF8);
        foreach ((string name, byte[] bytes) in entries)
        {
            ZipArchiveEntry entry = archive.CreateEntry(
                name,
                CompressionLevel.Optimal);
            using Stream output = entry.Open();
            output.Write(bytes);
        }
        return path;
    }

    internal static string CreateCompressedRatioZip(TestDirectory testRoot)
    {
        return CreateNamedZip(
            testRoot,
            "compression-ratio.zip",
            ("highly-compressible.bin", new byte[64 * 1024]));
    }

    internal static string CreateSymlinkAttributeZip(TestDirectory testRoot)
    {
        string path = System.IO.Path.Combine(testRoot.Path, "symlink-entry.zip");
        using FileStream stream = new(
            path,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None);
        using var archive = new ZipArchive(
            stream,
            ZipArchiveMode.Create,
            leaveOpen: false,
            Encoding.UTF8);
        ZipArchiveEntry entry = archive.CreateEntry(
            "linked.exe",
            CompressionLevel.Optimal);
        using (Stream output = entry.Open())
        {
            output.Write(ExecutableBytes);
        }
        entry.ExternalAttributes = unchecked((int)0xA0000000);
        return path;
    }

    internal static string CreateTruncatedZip(TestDirectory testRoot)
    {
        string path = CreateNamedZip(
            testRoot,
            "truncated.zip",
            ("entry.bin", DataBytes));
        using FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Write,
            FileShare.None);
        stream.SetLength(stream.Length - 1);
        return path;
    }

    internal static string Sha256Hex(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    internal static string[] SnapshotTree(TestDirectory testRoot)
    {
        var rows = new List<string>();
        foreach (string path in Directory.EnumerateFileSystemEntries(
                     testRoot.Path,
                     "*",
                     SearchOption.AllDirectories))
        {
            FileAttributes attributes = File.GetAttributes(path);
            string relative = System.IO.Path.GetRelativePath(testRoot.Path, path)
                .Replace(System.IO.Path.DirectorySeparatorChar, '/');
            if ((attributes & FileAttributes.Directory) != 0)
            {
                rows.Add($"{relative}|D");
            }
            else
            {
                var file = new FileInfo(path);
                rows.Add($"{relative}|F|{file.Length}|{file.LastWriteTimeUtc.Ticks}");
            }
        }
        rows.Sort(StringComparer.Ordinal);
        return [.. rows];
    }

    private static void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(
            System.IO.Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("fixture.parent"));
        using FileStream stream = new(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None);
        stream.Write(bytes);
    }

    private sealed record EntryDefinition(string RelativePath, byte[] Bytes);
}

internal sealed record DirectoryFixture(string Root);
internal sealed record ZipFixture(string Path);
internal sealed record UnsafeZipSet(
    string CaseDuplicate,
    string Traversal,
    string LeadingRoot,
    string Backslash,
    string AlternateDataStream,
    string WindowsInvalid,
    string Truncated);
