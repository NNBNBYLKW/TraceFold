using TraceFold.Media.Application.Software;

namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class SoftwarePackageRow
{
    public Guid AssetId { get; set; }
    public Guid ImportOperationId { get; set; }
    public Guid StageOperationId { get; set; }
    public Guid PublicationId { get; set; }
    public SoftwarePackageSourceKind SourceKind { get; set; }
    public required string SourceFullPath { get; set; }
    public long? SourceLength { get; set; }
    public string? SourceSha256 { get; set; }
    public required string SourceInventorySha256 { get; set; }
    public long TotalCompressedBytes { get; set; }

    public required string RelativePayloadPath { get; set; }
    public required string NormalizedRelativePath { get; set; }
    public required string PayloadSha256 { get; set; }
    public int PayloadVersion { get; set; }
    public long TotalFileBytes { get; set; }
    public int FileCount { get; set; }
    public int DirectoryCount { get; set; }

    public required string ContainerVolumeSerialNumber { get; set; }
    public required string ContainerFileId { get; set; }
    public required string TargetPayloadVolumeSerialNumber { get; set; }
    public required string TargetPayloadFileId { get; set; }
    public DateTimeOffset PublishedAtUtc { get; set; }

    public MediaAssetRow Asset { get; set; } = null!;
    public ICollection<SoftwarePackageEntryRow> Entries { get; } = [];
    public ICollection<SoftwareLaunchEntryRow> LaunchEntries { get; } = [];
}
