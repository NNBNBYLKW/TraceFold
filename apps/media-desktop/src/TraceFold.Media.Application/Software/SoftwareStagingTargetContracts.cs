using System.Buffers;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;

namespace TraceFold.Media.Application.Software;

/// <summary>
/// Source observation identity. It remains separate from target payload identity
/// and never grants access to either path.
/// </summary>
public sealed record SoftwareSourceIdentity
{
    internal SoftwareSourceIdentity(SoftwarePackagePreview source)
    {
        ArgumentNullException.ThrowIfNull(source);
        SourceKind = source.SourceKind;
        SourceFullPath = source.SourceFullPath;
        SourceLength = source.SourceLength;
        SourceSha256 = source.SourceSha256;
        InventorySha256 = source.InventorySha256;
    }

    public SoftwarePackageSourceKind SourceKind { get; }
    public string SourceFullPath { get; }
    public long? SourceLength { get; }
    public string? SourceSha256 { get; }
    public string InventorySha256 { get; }
}

/// <summary>
/// Source-neutral entry in the payload that a staging target must contain.
/// ZIP-specific compression, CRC and timestamp fields are intentionally absent.
/// </summary>
public sealed record SoftwareTargetPayloadEntry(
    string RelativePath,
    SoftwareEntryKind Kind,
    long Length,
    string? Sha256);

/// <summary>
/// Complete target payload. Equality of PayloadSha256 does not grant file access
/// or replace inspection of the complete physical target tree.
/// </summary>
public sealed class SoftwareTargetPayload
{
    internal SoftwareTargetPayload(
        SoftwareSourceIdentity source,
        IReadOnlyList<SoftwareTargetPayloadEntry> entries,
        long totalFileBytes,
        string payloadSha256)
    {
        Source = source;
        Entries = Array.AsReadOnly(entries.ToArray());
        TotalFileBytes = totalFileBytes;
        PayloadSha256 = payloadSha256;
    }

    public SoftwareSourceIdentity Source { get; }
    public ReadOnlyCollection<SoftwareTargetPayloadEntry> Entries { get; }
    public long TotalFileBytes { get; }
    public string PayloadSha256 { get; }
    public int FileCount => Entries.Count(item => item.Kind == SoftwareEntryKind.File);
    public int DirectoryCount =>
        Entries.Count(item => item.Kind == SoftwareEntryKind.Directory);

    public bool MatchesCompleteDirectory(SoftwarePackagePreview target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.SourceKind != SoftwarePackageSourceKind.Directory
            || target.Entries.Count != Entries.Count)
            return false;
        for (int index = 0; index < Entries.Count; index++)
        {
            SoftwareTargetPayloadEntry expected = Entries[index];
            SoftwarePackageEntry actual = target.Entries[index];
            if (!StringComparer.Ordinal.Equals(expected.RelativePath, actual.RelativePath)
                || expected.Kind != actual.Kind
                || expected.Length != actual.Length
                || !StringComparer.Ordinal.Equals(expected.Sha256, actual.Sha256))
                return false;
        }
        return true;
    }
}

/// <summary>
/// Pure projection from a complete source observation to the exact directory tree
/// that staging must create. No filesystem or operation capability is acquired.
/// </summary>
public static class SoftwareTargetPayloadPlanner
{
    public static SoftwareTargetPayload Create(
        SoftwarePackagePreview source,
        SoftwarePreviewLimits limits)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        if (source.TotalFileBytes > limits.MaximumTotalFileBytes)
            throw Invalid(SoftwarePreviewErrorCode.PackageLimit);

        var files = new Dictionary<string, SoftwareTargetPayloadEntry>(
            StringComparer.OrdinalIgnoreCase);
        var directories = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase);
        long totalFileBytes = 0;
        foreach (SoftwarePackageEntry entry in source.Entries)
        {
            ValidateBudgets(entry.RelativePath, limits);
            if (entry.Kind == SoftwareEntryKind.File)
            {
                if (entry.Length > limits.MaximumSingleFileBytes)
                    throw Invalid(SoftwarePreviewErrorCode.PackageLimit);
                totalFileBytes = checked(totalFileBytes + entry.Length);
                RequireFileBudget(files.Count, directories.Count, limits);
                if (!files.TryAdd(entry.CollisionKey,
                        new(entry.RelativePath, entry.Kind, entry.Length, entry.Sha256)))
                    throw Invalid(SoftwarePreviewErrorCode.MemberAmbiguous);
            }
            else
            {
                AddDirectoryAndParents(
                    entry.RelativePath, directories, files.Count, limits);
            }
            AddParentDirectories(
                entry.RelativePath, directories, files.Count, limits);
        }
        if (totalFileBytes != source.TotalFileBytes)
            throw Invalid(SoftwarePreviewErrorCode.InvalidRequest);

        foreach (string directory in directories.Values)
        {
            if (files.ContainsKey(
                    directory.Normalize(NormalizationForm.FormC)))
                throw Invalid(SoftwarePreviewErrorCode.MemberAmbiguous);
        }
        foreach (SoftwareTargetPayloadEntry file in files.Values)
        {
            string? parent = Parent(file.RelativePath);
            while (parent is not null)
            {
                if (files.ContainsKey(
                        parent.Normalize(NormalizationForm.FormC)))
                    throw Invalid(SoftwarePreviewErrorCode.MemberAmbiguous);
                parent = Parent(parent);
            }
        }

        int entryCount = checked(files.Count + directories.Count);
        if (entryCount > limits.MaximumEntries
            || directories.Count > limits.MaximumDirectories)
            throw Invalid(SoftwarePreviewErrorCode.PackageLimit);

        SoftwareTargetPayloadEntry[] entries =
        [
            .. files.Values,
            .. directories.Values.Select(path =>
                new SoftwareTargetPayloadEntry(path, SoftwareEntryKind.Directory, 0, null))
        ];
        Array.Sort(entries, static (left, right) =>
            StringComparer.Ordinal.Compare(left.RelativePath, right.RelativePath));
        string payloadSha256 = ComputePayloadSha256(entries);
        return new(new(source), entries, totalFileBytes, payloadSha256);
    }

    private static void AddDirectoryAndParents(
        string path, Dictionary<string, string> directories, int fileCount,
        SoftwarePreviewLimits limits)
    {
        string? current = path;
        while (current is not null)
        {
            AddDirectory(current, directories, fileCount, limits);
            current = Parent(current);
        }
    }

    private static void AddParentDirectories(
        string path, Dictionary<string, string> directories, int fileCount,
        SoftwarePreviewLimits limits)
    {
        string? current = Parent(path);
        while (current is not null)
        {
            AddDirectory(current, directories, fileCount, limits);
            current = Parent(current);
        }
    }

    private static void AddDirectory(
        string path, Dictionary<string, string> directories, int fileCount,
        SoftwarePreviewLimits limits)
    {
        string key = path.Normalize(NormalizationForm.FormC);
        if (!directories.TryGetValue(key, out string? existing))
        {
            RequireDirectoryBudget(fileCount, directories.Count, limits);
            directories.Add(key, path);
            return;
        }
        if (existing is null || !StringComparer.Ordinal.Equals(existing, path))
            throw Invalid(SoftwarePreviewErrorCode.MemberAmbiguous);
    }

    private static void RequireFileBudget(
        int fileCount, int directoryCount, SoftwarePreviewLimits limits)
    {
        if (checked(fileCount + directoryCount + 1) > limits.MaximumEntries)
            throw Invalid(SoftwarePreviewErrorCode.PackageLimit);
    }

    private static void RequireDirectoryBudget(
        int fileCount, int directoryCount, SoftwarePreviewLimits limits)
    {
        if (checked(fileCount + directoryCount + 1) > limits.MaximumEntries
            || checked(directoryCount + 1) > limits.MaximumDirectories)
            throw Invalid(SoftwarePreviewErrorCode.PackageLimit);
    }

    private static void ValidateBudgets(string path, SoftwarePreviewLimits limits)
    {
        string[] parts = path.Split('/');
        if (parts.Length > limits.MaximumDepth
            || Encoding.UTF8.GetByteCount(path) > limits.MaximumRelativePathBytes)
            throw Invalid(SoftwarePreviewErrorCode.PackageLimit);
        if (parts.Any(part =>
                Encoding.UTF8.GetByteCount(part) > limits.MaximumMemberNameBytes))
            throw Invalid(SoftwarePreviewErrorCode.PackageLimit);
    }

    private static string PayloadSha256(IReadOnlyList<SoftwareTargetPayloadEntry> entries)
    {
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(
                   buffer, new UTF8Encoding(false, true), leaveOpen: true))
        {
            writer.Write("tracefold-software-target-payload-v1");
            writer.Write(entries.Count);
            foreach (SoftwareTargetPayloadEntry entry in entries)
            {
                writer.Write(entry.RelativePath);
                writer.Write((byte)entry.Kind);
                writer.Write(entry.Length);
                writer.Write(entry.Sha256 ?? "");
            }
        }
        return Convert.ToHexString(SHA256.HashData(buffer.GetBuffer().AsSpan(
            0, checked((int)buffer.Length))));
    }

    public static string ComputePayloadSha256(
        IReadOnlyList<SoftwareTargetPayloadEntry> entries) =>
        PayloadSha256(entries);

    private static string? Parent(string relativePath)
    {
        int slash = relativePath.LastIndexOf('/');
        return slash < 0 ? null : relativePath[..slash];
    }

    private static SoftwarePreviewException Invalid(string code) => new(code);
}
