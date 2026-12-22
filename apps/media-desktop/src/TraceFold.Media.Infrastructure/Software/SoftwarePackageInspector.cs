using System.Buffers;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Filesystem;

namespace TraceFold.Media.Infrastructure.Software;

/// <summary>
/// Read-only package inventory. It never extracts, copies, imports, launches,
/// deletes or repairs a package. Constructor and default values perform no IO.
/// Metadata reconciliation rejects observed changes; it is not a physical
/// sandbox, copy capability or atomic snapshot against a non-cooperating writer.
/// </summary>
public sealed class SoftwarePackageInspector : ISoftwarePackageInspector
{
    private const string CloseFailureDataKey = "software.preview.close_failures";
    private static readonly uint[] Crc32Table = BuildCrc32Table();
    private readonly Func<string, Stream> _openRead;

    public SoftwarePackageInspector() : this(OpenRead) { }

    internal SoftwarePackageInspector(Func<string, Stream> openRead)
        => _openRead = openRead ?? throw new ArgumentNullException(nameof(openRead));

    public async Task<SoftwarePackagePreview> InspectAsync(SoftwarePreviewRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(request.Limits);
            request.Limits.Validate();
            if (!Enum.IsDefined(request.SourceKind)
                || string.IsNullOrWhiteSpace(request.FullPath)
                || !Path.IsPathFullyQualified(request.FullPath))
                throw Invalid(SoftwarePreviewErrorCode.InvalidRequest);
            return request.SourceKind switch
            {
                SoftwarePackageSourceKind.ZipArchive => await InspectZipAsync(request,
                    cancellationToken),
                SoftwarePackageSourceKind.Directory => await InspectDirectoryAsync(request,
                    cancellationToken),
                _ => throw Invalid(SoftwarePreviewErrorCode.InvalidRequest)
            };
        }
        catch (SoftwarePreviewException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (ComicException error) { throw Translate(error); }
        catch (ControlledPathException error)
        {
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.MemberPathInvalid, error);
        }
        catch (InvalidDataException error)
        {
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.PackageInvalid, error);
        }
        catch (EndOfStreamException error)
        {
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.EntryCorrupt, error);
        }
        catch (FileNotFoundException error)
        {
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.SourceMissing, error);
        }
        catch (DirectoryNotFoundException error)
        {
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.SourceMissing, error);
        }
        catch (OverflowException error)
        {
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.PackageLimit, error);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.SourceUnavailable, error);
        }
        catch (NotSupportedException error)
        {
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.PackageUnsupported, error);
        }
        catch (ArgumentException error)
        {
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.InvalidRequest, error);
        }
        catch (Exception error)
        {
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.Unknown, error);
        }
    }

    private async Task<SoftwarePackagePreview> InspectZipAsync(
        SoftwarePreviewRequest request, CancellationToken token)
    {
        string path = ExactPath(request.FullPath);
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.Directory) != 0
            || (attributes & FileAttributes.ReparsePoint) != 0)
            throw Invalid(SoftwarePreviewErrorCode.InvalidRequest);

        FileStream? file = null;
        ZipArchive? archive = null;
        SoftwarePackagePreview? result = null;
        Exception? primary = null;
        var closeFailures = new List<Exception>();
        try
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.RandomAccess);
            SoftwarePreviewLimits limits = request.Limits;
            if (file.Length <= 0 || file.Length > limits.MaximumArchiveBytes)
                throw new SoftwarePreviewException(SoftwarePreviewErrorCode.PackageLimit);
            long initialLength = file.Length;
            string initialSha = await HashWholeArchiveAsync(file, token);
            DateTime initialWriteUtc = File.GetLastWriteTimeUtc(path);

            IReadOnlyList<CbzZipMember> before = await SoftwareZipPreflightAdapter.ReadAsync(
                file, limits, token);
            ValidateMemberMetadata(before, limits);
            file.Position = 0;

            ZipArchive openedArchive = new(file, ZipArchiveMode.Read, leaveOpen: true,
                new UTF8Encoding(false, true));
            archive = openedArchive;
            if (archive.Entries.Count != before.Count)
                throw Invalid(SoftwarePreviewErrorCode.PackageInvalid);
            Dictionary<string, ZipArchiveEntry> actualEntries = archive.Entries
                .ToDictionary(item => item.FullName, StringComparer.Ordinal);
            var collisionPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var output = new List<SoftwarePackageEntry>(before.Count);
            int directories = 0;
            long totalFileBytes = 0, totalCompressedBytes = 0;

            foreach (CbzZipMember member in before)
            {
                token.ThrowIfCancellationRequested();
                bool isDirectory = member.Name.EndsWith('/');
                string relative = ValidateRelativePath(member.Name, isDirectory, limits);
                if (!collisionPaths.Add(
                        relative.Normalize(NormalizationForm.FormC)))
                    throw Invalid(SoftwarePreviewErrorCode.MemberAmbiguous);
                if (!actualEntries.TryGetValue(member.Name, out ZipArchiveEntry? entry))
                    throw Invalid(SoftwarePreviewErrorCode.PackageInvalid);
                if (((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000
                    || (entry.ExternalAttributes & 0x400) != 0)
                    throw new SoftwarePreviewException(
                        SoftwarePreviewErrorCode.MemberPathInvalid);

                if (isDirectory)
                {
                    directories++;
                    if (directories > limits.MaximumDirectories || entry.Length != 0
                        || member.Length != 0)
                        throw new SoftwarePreviewException(
                            SoftwarePreviewErrorCode.PackageLimit);
                    output.Add(new(relative, SoftwareEntryKind.Directory, 0,
                        zipDosLastWrite: member.DosLastWrite));
                    continue;
                }

                if (entry.Length != member.Length
                    || entry.CompressedLength != member.CompressedLength)
                    throw Invalid(SoftwarePreviewErrorCode.PackageInvalid);
                if (entry.Length > limits.MaximumSingleFileBytes)
                    throw new SoftwarePreviewException(SoftwarePreviewErrorCode.PackageLimit);
                long remaining = checked(limits.MaximumTotalFileBytes - totalFileBytes);
                (long length, string sha, uint crc) = await ReadWithCloseAsync(
                    entry.Open, Math.Min(limits.MaximumSingleFileBytes, remaining),
                    token, checkLength: false, computeCrc32: true)
                    .ConfigureAwait(false);
                if (length != member.Length || crc != member.Crc32)
                    throw new SoftwarePreviewException(SoftwarePreviewErrorCode.EntryCorrupt);
                if (length > 0 && (member.CompressedLength == 0
                    || length > (decimal)member.CompressedLength
                        * limits.MaximumCompressionRatio))
                    throw new SoftwarePreviewException(SoftwarePreviewErrorCode.PackageLimit);
                totalFileBytes = checked(totalFileBytes + length);
                totalCompressedBytes = checked(totalCompressedBytes + member.CompressedLength);
                output.Add(new(relative, SoftwareEntryKind.File, length, sha,
                    member.CompressedLength, member.Crc32, member.DosLastWrite));
            }

            ZipArchive closingArchive = openedArchive;
            archive = null;
            closingArchive.Dispose();
            file.Position = 0;
            IReadOnlyList<CbzZipMember> after = await SoftwareZipPreflightAdapter.ReadAsync(
                file, limits, token);
            if (!before.SequenceEqual(after)
                || file.Length != initialLength
                || File.GetLastWriteTimeUtc(path) != initialWriteUtc
                || !StringComparer.Ordinal.Equals(initialSha,
                    await HashWholeArchiveAsync(file, token)))
                throw new SoftwarePreviewException(SoftwarePreviewErrorCode.SourceChanged);
            ValidateTree(output, limits);
            result = BuildPreview(request.SourceKind, path, initialLength, initialSha,
                output, totalFileBytes, totalCompressedBytes);
        }
        catch (Exception error)
        {
            primary = error;
        }
        finally
        {
            if (archive is not null)
            {
                try { archive.Dispose(); }
                catch (Exception error) { closeFailures.Add(error); }
            }
            if (file is not null)
            {
                try { await file.DisposeAsync().ConfigureAwait(false); }
                catch (Exception error) { closeFailures.Add(error); }
            }
        }
        ThrowInspectionFailures(primary, closeFailures);
        return result ?? throw Invalid(SoftwarePreviewErrorCode.Unknown);
    }

    private async Task<SoftwarePackagePreview> InspectDirectoryAsync(
        SoftwarePreviewRequest request, CancellationToken token)
    {
        SoftwarePreviewLimits limits = request.Limits;
        string root = DirectoryRoot(request.FullPath);
        IReadOnlyList<DirectoryEntry> before = ScanDirectory(root, limits, token);
        var output = new List<SoftwarePackageEntry>(before.Count);
        long totalFileBytes = 0;
        foreach (DirectoryEntry entry in before)
        {
            token.ThrowIfCancellationRequested();
            string path = ControlledPathGuard.RequireDescendant(root, entry.FullPath);
            ControlledReparseGuard.RejectPath(root, path, includeCandidate: true);
            if (entry.Kind == SoftwareEntryKind.Directory)
            {
                output.Add(new(entry.RelativePath, SoftwareEntryKind.Directory, 0,
                    lastWriteTimeUtc: entry.LastWriteUtc));
                continue;
            }
            long remaining = checked(limits.MaximumTotalFileBytes - totalFileBytes);
            long maximumReadBytes = Math.Min(limits.MaximumSingleFileBytes, remaining);
            if (entry.Length > maximumReadBytes)
                throw new SoftwarePreviewException(SoftwarePreviewErrorCode.PackageLimit);
            (long actualLength, string sha, _) = await ReadWithCloseAsync(
                () => _openRead(path), maximumReadBytes, token,
                checkLength: true, computeCrc32: false)
                .ConfigureAwait(false);
            if (actualLength != entry.Length)
                throw new SoftwarePreviewException(SoftwarePreviewErrorCode.SourceChanged);
            FileInfo after = new(path);
            FileAttributes attributes = after.Attributes;
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new SoftwarePreviewException(
                    SoftwarePreviewErrorCode.MemberPathInvalid);
            if ((attributes & FileAttributes.Directory) != 0
                || after.Length != actualLength
                || after.LastWriteTimeUtc != entry.LastWriteUtc)
                throw new SoftwarePreviewException(SoftwarePreviewErrorCode.SourceChanged);
            totalFileBytes = checked(totalFileBytes + actualLength);
            output.Add(new(entry.RelativePath, SoftwareEntryKind.File, actualLength, sha,
                lastWriteTimeUtc: entry.LastWriteUtc));
        }
        IReadOnlyList<DirectoryEntry> afterScan = ScanDirectory(root, limits, token);
        if (!before.SequenceEqual(afterScan))
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.SourceChanged);
        ValidateTree(output, limits);
        return BuildPreview(request.SourceKind, root, null, null, output, totalFileBytes, 0);
    }

    private static async Task<string> HashWholeArchiveAsync(FileStream file,
        CancellationToken token)
    {
        file.Position = 0;
        return Convert.ToHexString(await SHA256.HashDataAsync(file, token));
    }

    private static async Task<(long Length, string Sha256, uint Crc32)> ReadWithCloseAsync(
        Func<Stream> open, long maximumBytes, CancellationToken token,
        bool checkLength, bool computeCrc32)
    {
        Stream? input = null;
        Exception? primary = null;
        var closeFailures = new List<Exception>();
        (long Length, string Sha256, uint Crc32) result = default;
        try
        {
            input = open();
            if (checkLength && input.Length > maximumBytes)
                throw new SoftwarePreviewException(SoftwarePreviewErrorCode.PackageLimit);
            result = await HashAndCrcAsync(
                input,
                maximumBytes,
                token,
                computeCrc32);
        }
        catch (Exception error)
        {
            primary = error;
        }
        finally
        {
            if (input is not null)
            {
                try { await input.DisposeAsync().ConfigureAwait(false); }
                catch (Exception error) { closeFailures.Add(error); }
            }
        }
        ThrowInspectionFailures(primary, closeFailures);
        return result;
    }

    private static void ThrowInspectionFailures(
        Exception? primary, IReadOnlyList<Exception> closeFailures)
    {
        if (primary is null && closeFailures.Count == 0) return;
        if (primary is null)
        {
            var closeOnly = new SoftwarePreviewException(
                SoftwarePreviewErrorCode.SourceUnavailable, closeFailures[0]);
            closeOnly.Data[CloseFailureDataKey] = closeFailures.ToArray();
            throw closeOnly;
        }
        if (closeFailures.Count != 0)
        {
            IEnumerable<Exception> prior =
                primary.Data[CloseFailureDataKey] is IEnumerable<Exception> existing
                    ? existing
                    : Array.Empty<Exception>();
            primary.Data[CloseFailureDataKey] =
                prior.Concat(closeFailures).ToArray();
        }
        ExceptionDispatchInfo.Capture(primary).Throw();
    }

    private static async Task<(long Length, string Sha256, uint Crc32)> HashAndCrcAsync(
        Stream input,
        long maximumBytes,
        CancellationToken token,
        bool computeCrc32)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(81920);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        uint crc = uint.MaxValue;
        long total = 0;
        try
        {
            while (true)
            {
                long remaining = maximumBytes - total;
                int request = remaining >= buffer.Length ? buffer.Length : (int)remaining + 1;
                int read = await input.ReadAsync(buffer.AsMemory(0, request), token);
                if (read == 0) break;
                total = checked(total + read);
                if (total > maximumBytes)
                    throw new SoftwarePreviewException(SoftwarePreviewErrorCode.PackageLimit);
                hash.AppendData(buffer, 0, read);
                if (computeCrc32)
                {
                    for (int index = 0; index < read; index++)
                        crc = Crc32Table[(crc ^ buffer[index]) & 0xff] ^ (crc >> 8);
                }
            }
            return (
                total,
                Convert.ToHexString(hash.GetHashAndReset()),
                computeCrc32 ? ~crc : 0);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    private static IReadOnlyList<DirectoryEntry> ScanDirectory(string root,
        SoftwarePreviewLimits limits, CancellationToken token)
    {
        ControlledReparseGuard.RejectPath(root, root, includeCandidate: true);
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((root, 0));
        var entries = new List<DirectoryEntry>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int totalEntries = 0, directories = 0;
        long totalBytes = 0;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            ReturnSpecialDirectories = false,
            AttributesToSkip = 0
        };
        while (pending.TryPop(out (string Path, int Depth) current))
        {
            token.ThrowIfCancellationRequested();
            ControlledReparseGuard.RejectPath(root, current.Path, includeCandidate: true);
            foreach (string path in Directory.EnumerateFileSystemEntries(
                         current.Path, "*", options))
            {
                token.ThrowIfCancellationRequested();
                if (++totalEntries > limits.MaximumEntries)
                    throw new SoftwarePreviewException(SoftwarePreviewErrorCode.PackageLimit);
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new SoftwarePreviewException(
                        SoftwarePreviewErrorCode.MemberPathInvalid);
                string rawRelative = Path.GetRelativePath(root, path)
                    .Replace(Path.DirectorySeparatorChar, '/')
                    .Replace(Path.AltDirectorySeparatorChar, '/');
                bool directory = (attributes & FileAttributes.Directory) != 0;
                if (directory && ++directories > limits.MaximumDirectories)
                    throw new SoftwarePreviewException(SoftwarePreviewErrorCode.PackageLimit);
                string relative = ValidateRelativePath(rawRelative, directory: false,
                    limits, depth: current.Depth + 1);
                if (!keys.Add(
                        relative.Normalize(NormalizationForm.FormC)))
                    throw new SoftwarePreviewException(
                        SoftwarePreviewErrorCode.MemberAmbiguous);
                if (directory)
                {
                    entries.Add(new(relative, path, SoftwareEntryKind.Directory, 0,
                        File.GetLastWriteTimeUtc(path)));
                    pending.Push((path, current.Depth + 1));
                    continue;
                }
                long length = new FileInfo(path).Length;
                totalBytes = checked(totalBytes + length);
                if (length > limits.MaximumSingleFileBytes
                    || totalBytes > limits.MaximumTotalFileBytes)
                    throw new SoftwarePreviewException(SoftwarePreviewErrorCode.PackageLimit);
                entries.Add(new(relative, path, SoftwareEntryKind.File, length,
                    File.GetLastWriteTimeUtc(path)));
            }
        }
        return entries.OrderBy(item => item.RelativePath, StringComparer.Ordinal).ToArray();
    }

    private static string DirectoryRoot(string fullPath)
    {
        string root = ExactPath(fullPath);
        FileAttributes attributes = File.GetAttributes(root);
        if ((attributes & FileAttributes.Directory) == 0
            || (attributes & FileAttributes.ReparsePoint) != 0)
            throw Invalid(SoftwarePreviewErrorCode.InvalidRequest);
        return root;
    }

    private static void ValidateMemberMetadata(IReadOnlyList<CbzZipMember> members,
        SoftwarePreviewLimits limits)
    {
        if (members.Count > limits.MaximumEntries)
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.PackageLimit);
    }

    private static void ValidateTree(IReadOnlyList<SoftwarePackageEntry> entries,
        SoftwarePreviewLimits limits)
    {
        if (entries.Count > limits.MaximumEntries
            || entries.Count(item => item.Kind == SoftwareEntryKind.Directory)
                > limits.MaximumDirectories
            || entries.Select(item => item.RelativePath)
                .Select(path => path.Normalize(NormalizationForm.FormC))
                .Distinct(StringComparer.OrdinalIgnoreCase).Count()
                != entries.Count)
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.MemberAmbiguous);
        var files = entries.Where(item => item.Kind == SoftwareEntryKind.File)
            .ToDictionary(
                item => item.RelativePath.Normalize(NormalizationForm.FormC),
                StringComparer.OrdinalIgnoreCase);
        foreach (SoftwarePackageEntry entry in entries)
        {
            string? parent = Parent(entry.RelativePath);
            while (parent is not null)
            {
                if (files.ContainsKey(
                        parent.Normalize(NormalizationForm.FormC)))
                    throw new SoftwarePreviewException(
                        SoftwarePreviewErrorCode.MemberAmbiguous);
                parent = Parent(parent);
            }
        }
    }

    private static SoftwarePackagePreview BuildPreview(SoftwarePackageSourceKind kind,
        string sourcePath, long? sourceLength, string? sourceSha256,
        IReadOnlyList<SoftwarePackageEntry> entries, long totalFileBytes,
        long totalCompressedBytes)
    {
        SoftwarePackageEntry[] sorted = entries
            .OrderBy(item => item.RelativePath, StringComparer.Ordinal).ToArray();
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, new UTF8Encoding(false, true), leaveOpen: true))
        {
            writer.Write("tracefold-software-preview-inventory-v1");
            writer.Write((byte)kind);
            foreach (SoftwarePackageEntry entry in sorted)
            {
                writer.Write(entry.RelativePath);
                writer.Write((byte)entry.Kind);
                writer.Write(entry.Length);
                writer.Write(entry.Sha256 ?? "");
            }
        }
        string digest = Convert.ToHexString(SHA256.HashData(buffer.ToArray()));
        return new(kind, sourcePath, sourceLength, sourceSha256, sorted, totalFileBytes,
            totalCompressedBytes, digest);
    }

    private static string ValidateRelativePath(string value, bool directory,
        SoftwarePreviewLimits limits, int? depth = null)
    {
        if (string.IsNullOrWhiteSpace(value) || Path.IsPathRooted(value)
            || value[0] == '/' || value.Contains('\\') || value.Contains(':'))
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.MemberPathInvalid);
        if (directory)
        {
            if (!value.EndsWith('/')) throw new SoftwarePreviewException(
                SoftwarePreviewErrorCode.MemberPathInvalid);
            value = value[..^1];
        }
        else if (value.EndsWith('/'))
        {
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.MemberPathInvalid);
        }
        string[] parts = value.Split('/');
        int actualDepth = depth ?? parts.Length;
        if (actualDepth > limits.MaximumDepth
            || Encoding.UTF8.GetByteCount(value) > limits.MaximumRelativePathBytes)
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.PackageLimit);
        foreach (string part in parts)
        {
            if (part.Length is 0 or > 255 || part is "." or ".."
                || part.EndsWith('.') || part.EndsWith(' ')
                || part.Any(character => char.IsControl(character)
                    || "<>:\"|?*".Contains(character))
                || IsReservedDeviceName(part.Normalize(NormalizationForm.FormC)))
                throw new SoftwarePreviewException(
                    SoftwarePreviewErrorCode.MemberPathInvalid);
            if (Encoding.UTF8.GetByteCount(part) > limits.MaximumMemberNameBytes)
                throw new SoftwarePreviewException(
                    SoftwarePreviewErrorCode.PackageLimit);
        }
        return string.Join('/', parts);
    }

    private static bool IsReservedDeviceName(string segment)
    {
        string stem = segment.Split('.')[0];
        return stem.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || stem.Length == 4
            && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
            && stem[3] is >= '1' and <= '9';
    }

    private static string? Parent(string relativePath)
    {
        int slash = relativePath.LastIndexOf('/');
        return slash < 0 ? null : relativePath[..slash];
    }

    private static string ExactPath(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        {
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.InvalidRequest, error);
        }
    }

    private static Stream OpenRead(string path) => new FileStream(
        path,
        new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan
        });

    private static SoftwarePreviewException Translate(ComicException error) =>
        new(error.Code switch
        {
            ComicErrorCode.SourceMissing => SoftwarePreviewErrorCode.SourceMissing,
            ComicErrorCode.SourceUnavailable => SoftwarePreviewErrorCode.SourceUnavailable,
            ComicErrorCode.SourceChanged => SoftwarePreviewErrorCode.SourceChanged,
            ComicErrorCode.ArchiveInvalid => SoftwarePreviewErrorCode.PackageInvalid,
            ComicErrorCode.ArchiveUnsupported => SoftwarePreviewErrorCode.PackageUnsupported,
            ComicErrorCode.ArchiveLimit => SoftwarePreviewErrorCode.PackageLimit,
            ComicErrorCode.MemberPathInvalid => SoftwarePreviewErrorCode.MemberPathInvalid,
            ComicErrorCode.MemberAmbiguous => SoftwarePreviewErrorCode.MemberAmbiguous,
            ComicErrorCode.PageCorrupt => SoftwarePreviewErrorCode.EntryCorrupt,
            _ => SoftwarePreviewErrorCode.PackageInvalid
        }, error);

    private static SoftwarePreviewException Invalid(string code) => new(code);

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (int index = 0; index < table.Length; index++)
        {
            uint value = (uint)index;
            for (int bit = 0; bit < 8; bit++)
                value = (value & 1) == 0 ? value >> 1 : 0xedb88320U ^ (value >> 1);
            table[index] = value;
        }
        return table;
    }

    private sealed record DirectoryEntry(string RelativePath, string FullPath,
        SoftwareEntryKind Kind, long Length, DateTime LastWriteUtc);
}
