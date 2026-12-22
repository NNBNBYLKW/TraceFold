using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;

namespace TraceFold.Media.Application.Software.Import;

/// <summary>Immutable full business intent; its hash is NOT an access capability.</summary>
public sealed class SoftwareImportIntent
{
    private SoftwareImportIntent(Guid importOperationId, Guid proposedPackageId, SoftwarePackagePreview source,
        SoftwareTargetPayload payload, string displayName, SoftwareLaunchEntry[] launchEntries, SoftwarePreviewLimits limits)
    {
        ImportOperationId = importOperationId; ProposedPackageId = proposedPackageId;
        Source = source; Payload = payload; DisplayName = displayName;
        LaunchEntries = Array.AsReadOnly(launchEntries); Limits = limits;
        Entries = Array.AsReadOnly(payload.Entries.Select((entry, ordinal) =>
            new SoftwareImportEntry(ordinal, entry.RelativePath, entry.Kind, entry.Length, entry.Sha256)).ToArray());
        Fingerprint = ComputeFingerprint();
    }
    public Guid ImportOperationId { get; }
    public Guid ProposedPackageId { get; }
    public SoftwarePackagePreview Source { get; }
    public SoftwareTargetPayload Payload { get; }
    public string DisplayName { get; }
    public ReadOnlyCollection<SoftwareLaunchEntry> LaunchEntries { get; }
    public ReadOnlyCollection<SoftwareImportEntry> Entries { get; }
    public SoftwarePreviewLimits Limits { get; }
    public string Fingerprint { get; }

    public static SoftwareImportIntent Create(SoftwarePackageImportRequest request, Guid proposedPackageId,
        SoftwarePreviewLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        SoftwarePreviewLimits budget = (limits ?? new()) with { };
        budget.Validate();
        if (request.ImportOperationId == Guid.Empty || proposedPackageId == Guid.Empty || request.Source is null
            || string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Length > 256
            || request.DisplayName.Any(char.IsControl) || request.LaunchEntries is null
            || request.LaunchEntries.Count > 32 || request.Source.Entries.Count > budget.MaximumEntries
            || Encoding.UTF8.GetByteCount(request.Source.SourceFullPath) > 32767) throw Invalid();
        SoftwareTargetPayload payload = SoftwareTargetPayloadPlanner.Create(request.Source, budget);
        var files = payload.Entries.Where(entry => entry.Kind == SoftwareEntryKind.File)
            .Select(entry => entry.RelativePath).ToHashSet(StringComparer.Ordinal);
        var directories = payload.Entries.Where(entry => entry.Kind == SoftwareEntryKind.Directory)
            .Select(entry => entry.RelativePath).ToHashSet(StringComparer.Ordinal);
        var launches = new SoftwareLaunchEntry[request.LaunchEntries.Count];
        for (int index = 0; index < launches.Length; index++)
        {
            SoftwareLaunchEntry entry = request.LaunchEntries[index];
            if (entry is null || entry.RelativeFile is null || !files.Contains(entry.RelativeFile)
                || entry.RelativeWorkingDirectory is null
                || (entry.RelativeWorkingDirectory.Length != 0 && !directories.Contains(entry.RelativeWorkingDirectory))
                || entry.Arguments is null || entry.Arguments.Count > 32) throw Invalid();
            var arguments = new string[entry.Arguments.Count];
            int total = 0;
            for (int arg = 0; arg < arguments.Length; arg++)
            {
                string value = entry.Arguments[arg];
                if (value is null || value.Length > 2048 || value.Contains('\0')) throw Invalid();
                total = checked(total + value.Length);
                if (total > 8192) throw Invalid();
                arguments[arg] = value;
            }
            launches[index] = new(entry.RelativeFile, Array.AsReadOnly(arguments), entry.RelativeWorkingDirectory);
        }
        return new(request.ImportOperationId, proposedPackageId, request.Source, payload, request.DisplayName,
            launches, budget);
    }

    private string ComputeFingerprint()
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Number(long value)
        {
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(bytes, value); hash.AppendData(bytes);
        }
        void Text(string? value)
        {
            if (value is null) { Number(-1); return; }
            byte[] bytes = new UTF8Encoding(false, true).GetBytes(value);
            Number(bytes.Length); hash.AppendData(bytes);
        }
        // Deliberately excludes proposed PackageId: retries return the durable original ID.
        Text("tracefold-software-import-intent-v1"); Text(DisplayName);
        Number((int)Source.SourceKind); Text(Source.SourceFullPath); Number(Source.SourceLength ?? -1);
        Text(Source.SourceSha256); Text(Source.InventorySha256); Text(Payload.PayloadSha256);
        Number(Source.TotalFileBytes); Number(Source.TotalCompressedBytes); Number(Source.Entries.Count);
        foreach (SoftwarePackageEntry entry in Source.Entries)
        {
            Text(entry.RelativePath); Number((int)entry.Kind); Number(entry.Length); Text(entry.Sha256);
            Number(entry.CompressedLength ?? -1); Number(entry.Crc32 is uint crc ? (long)crc : -1);
            Number(entry.ZipDosLastWrite is uint dos ? (long)dos : -1); Text(entry.LastWriteTimeUtc?.ToString("O"));
        }
        Number(LaunchEntries.Count);
        foreach (SoftwareLaunchEntry entry in LaunchEntries)
        {
            Text(entry.RelativeFile); Text(entry.RelativeWorkingDirectory); Number(entry.Arguments.Count);
            foreach (string argument in entry.Arguments) Text(argument);
        }
        Number(Limits.MaximumEntries); Number(Limits.MaximumDirectories); Number(Limits.MaximumArchiveBytes);
        Number(Limits.MaximumCentralDirectoryBytes); Number(Limits.MaximumMemberNameBytes);
        Number(Limits.MaximumRelativePathBytes); Number(Limits.MaximumDepth); Number(Limits.MaximumSingleFileBytes);
        Number(Limits.MaximumTotalFileBytes); Number(Limits.MaximumCompressionRatio);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static SoftwareImportException Invalid() => new(SoftwareImportCode.InvalidRequest,
        SoftwareImportPhase.Prepare, SoftwareImportCommitKnowledge.NotAttempted);
}
