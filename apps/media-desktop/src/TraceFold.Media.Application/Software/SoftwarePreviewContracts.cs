using System.Collections.ObjectModel;
using System.Text;

namespace TraceFold.Media.Application.Software;

public enum SoftwarePackageSourceKind { ZipArchive, Directory }
public enum SoftwareEntryKind { File, Directory }

public static class SoftwarePreviewErrorCode
{
    public const string InvalidRequest = "software.preview.invalid_request";
    public const string SourceMissing = "software.preview.source_missing";
    public const string SourceUnavailable = "software.preview.source_unavailable";
    public const string SourceChanged = "software.preview.source_changed";
    public const string PackageInvalid = "software.preview.package_invalid";
    public const string PackageUnsupported = "software.preview.package_unsupported";
    public const string PackageLimit = "software.preview.package_limit";
    public const string MemberPathInvalid = "software.preview.member_path_invalid";
    public const string MemberAmbiguous = "software.preview.member_ambiguous";
    public const string EntryCorrupt = "software.preview.entry_corrupt";
    public const string Unknown = "software.preview.unknown";
}

public sealed class SoftwarePreviewException : IOException
{
    public SoftwarePreviewException(string code, Exception? innerException = null)
        : base(code, innerException) => Code = code;

    public string Code { get; }
}

/// <summary>No IO occurs when this value is constructed.</summary>
public sealed record SoftwarePreviewLimits
{
    public int MaximumEntries { get; init; } = 65534;
    public int MaximumDirectories { get; init; } = 16384;
    public long MaximumArchiveBytes { get; init; } = 2L * 1024 * 1024 * 1024;
    public int MaximumCentralDirectoryBytes { get; init; } = 32 * 1024 * 1024;
    public int MaximumMemberNameBytes { get; init; } = 4096;
    public int MaximumRelativePathBytes { get; init; } = 32767;
    public int MaximumDepth { get; init; } = 64;
    public long MaximumSingleFileBytes { get; init; } = 1024L * 1024 * 1024;
    public long MaximumTotalFileBytes { get; init; } = 4L * 1024 * 1024 * 1024;
    public int MaximumCompressionRatio { get; init; } = 1000;

    public void Validate()
    {
        if (MaximumEntries is < 1 or > 65534
            || MaximumDirectories is < 0 or > 65534
            || MaximumArchiveBytes is < 22 or > uint.MaxValue
            || MaximumCentralDirectoryBytes is < 46 or > 64 * 1024 * 1024
            || MaximumMemberNameBytes is < 1 or > 65535
            || MaximumRelativePathBytes is < 1 or > 32767
            || MaximumDepth is < 1 or > 128
            || MaximumSingleFileBytes < 0
            || MaximumTotalFileBytes < MaximumSingleFileBytes
            || MaximumCompressionRatio < 1)
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.InvalidRequest);
    }
}

public sealed record SoftwarePreviewRequest(string FullPath, SoftwarePackageSourceKind SourceKind)
{
    public SoftwarePreviewLimits Limits { get; init; } = new();
}

public sealed record SoftwarePackageEntry
{
    public SoftwarePackageEntry(
        string relativePath,
        SoftwareEntryKind kind,
        long length,
        string? sha256 = null,
        long? compressedLength = null,
        uint? crc32 = null,
        uint? zipDosLastWrite = null,
        DateTimeOffset? lastWriteTimeUtc = null)
    {
        if (string.IsNullOrWhiteSpace(relativePath)
            || Path.IsPathRooted(relativePath)
            || relativePath.Contains('\\')
            || relativePath.StartsWith('/')
            || relativePath.EndsWith('/')
            || relativePath.Split('/').Any(part =>
                part.Length == 0 || part is "." or ".."))
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.MemberPathInvalid);
        if (!Enum.IsDefined(kind) || length < 0)
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.InvalidRequest);
        if (kind == SoftwareEntryKind.Directory)
        {
            if (length != 0 || sha256 is not null || compressedLength is not null
                || crc32 is not null)
                throw new SoftwarePreviewException(SoftwarePreviewErrorCode.InvalidRequest);
        }
        else
        {
            if (sha256 is null || !IsSha256(sha256))
                throw new SoftwarePreviewException(SoftwarePreviewErrorCode.InvalidRequest);
            if (compressedLength < 0)
                throw new SoftwarePreviewException(SoftwarePreviewErrorCode.InvalidRequest);
            sha256 = sha256.ToUpperInvariant();
        }
        RelativePath = relativePath;
        CollisionKey = relativePath.Normalize(NormalizationForm.FormC);
        Kind = kind;
        Length = length;
        Sha256 = sha256;
        CompressedLength = compressedLength;
        Crc32 = crc32;
        ZipDosLastWrite = zipDosLastWrite;
        LastWriteTimeUtc = lastWriteTimeUtc;
    }

    public string RelativePath { get; }
    internal string CollisionKey { get; }
    public SoftwareEntryKind Kind { get; }
    public long Length { get; }
    public string? Sha256 { get; }
    public long? CompressedLength { get; }
    public uint? Crc32 { get; }
    public uint? ZipDosLastWrite { get; }
    public DateTimeOffset? LastWriteTimeUtc { get; }
    private static bool IsSha256(string value) =>
        value.Length == 64 && value.All(Uri.IsHexDigit);
}

/// <summary>
/// Complete read-only inventory observation. This is a data snapshot, never a
/// Space grant, copy capability or protection against a non-cooperating writer.
/// </summary>
public sealed class SoftwarePackagePreview
{
    public SoftwarePackagePreview(
        SoftwarePackageSourceKind sourceKind,
        string sourceFullPath,
        long? sourceLength,
        string? sourceSha256,
        IEnumerable<SoftwarePackageEntry> entries,
        long totalFileBytes,
        long totalCompressedBytes,
        string inventorySha256)
    {
        SoftwarePackageEntry[] values = entries?.ToArray()
            ?? throw new ArgumentNullException(nameof(entries));
        if (!Enum.IsDefined(sourceKind)
            || string.IsNullOrWhiteSpace(sourceFullPath)
            || !Path.IsPathFullyQualified(sourceFullPath)
            || totalFileBytes < 0 || totalCompressedBytes < 0
            || !IsSha256(inventorySha256))
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.InvalidRequest);
        if (sourceKind == SoftwarePackageSourceKind.ZipArchive)
        {
            if (sourceLength is not > 0 || sourceSha256 is null || !IsSha256(sourceSha256))
                throw new SoftwarePreviewException(SoftwarePreviewErrorCode.InvalidRequest);
            sourceSha256 = sourceSha256.ToUpperInvariant();
            if (values.Any(item => item.Kind == SoftwareEntryKind.File
                    && (item.CompressedLength is null || item.Crc32 is null
                        || item.ZipDosLastWrite is null || item.LastWriteTimeUtc is not null))
                || values.Any(item => item.Kind == SoftwareEntryKind.Directory
                    && (item.Sha256 is not null || item.CompressedLength is not null
                        || item.Crc32 is not null || item.ZipDosLastWrite is null
                        || item.LastWriteTimeUtc is not null)))
                throw new SoftwarePreviewException(SoftwarePreviewErrorCode.InvalidRequest);
        }
        else if (sourceLength is not null || sourceSha256 is not null
            || values.Any(item => item.CompressedLength is not null
                || item.Crc32 is not null || item.ZipDosLastWrite is not null))
        {
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.InvalidRequest);
        }
        long actualFileBytes = 0, actualCompressedBytes = 0;
        foreach (SoftwarePackageEntry item in values)
        {
            if (item.Kind != SoftwareEntryKind.File) continue;
            actualFileBytes = checked(actualFileBytes + item.Length);
            if (item.CompressedLength is long compressed)
                actualCompressedBytes = checked(actualCompressedBytes + compressed);
        }
        if (actualFileBytes != totalFileBytes
            || actualCompressedBytes != totalCompressedBytes)
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.InvalidRequest);
        string[] paths = values.Select(item => item.RelativePath).ToArray();
        if (!paths.SequenceEqual(paths.OrderBy(path => path, StringComparer.Ordinal))
            || values.Select(item => item.CollisionKey)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != values.Length)
            throw new SoftwarePreviewException(SoftwarePreviewErrorCode.MemberAmbiguous);

        SourceKind = sourceKind;
        SourceFullPath = Path.GetFullPath(sourceFullPath);
        SourceLength = sourceLength;
        SourceSha256 = sourceSha256;
        Entries = Array.AsReadOnly(values);
        TotalFileBytes = totalFileBytes;
        TotalCompressedBytes = totalCompressedBytes;
        InventorySha256 = inventorySha256.ToUpperInvariant();
    }

    public SoftwarePackageSourceKind SourceKind { get; }
    public string SourceFullPath { get; }
    public long? SourceLength { get; }
    public string? SourceSha256 { get; }
    public ReadOnlyCollection<SoftwarePackageEntry> Entries { get; }
    public long TotalFileBytes { get; }
    public long TotalCompressedBytes { get; }
    public string InventorySha256 { get; }
    public int FileCount => Entries.Count(item => item.Kind == SoftwareEntryKind.File);
    public int DirectoryCount => Entries.Count(item => item.Kind == SoftwareEntryKind.Directory);
    private static bool IsSha256(string value) =>
        value.Length == 64 && value.All(Uri.IsHexDigit);
}

/// <summary>Constructor/default behavior performs no filesystem or archive IO.</summary>
public interface ISoftwarePackageInspector
{
    Task<SoftwarePackagePreview> InspectAsync(
        SoftwarePreviewRequest request,
        CancellationToken cancellationToken);
}
