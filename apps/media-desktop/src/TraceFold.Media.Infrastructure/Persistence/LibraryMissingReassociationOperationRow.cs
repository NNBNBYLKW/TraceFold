namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class LibraryMissingReassociationOperationRow
{
    public Guid OperationId { get; set; }

    public Guid AssetId { get; set; }

    public Guid? PersistentSpaceId { get; set; }

    public long LibraryRootVolumeSerialNumber { get; set; }

    public required string LibraryRootFileId { get; set; }

    public int PayloadVersion { get; set; } = 1;

    public required string IntentSha256 { get; set; }

    public required string OldActualFilename { get; set; }

    public required string OldRelativePath { get; set; }

    public required string NewActualFilename { get; set; }

    public required string NewRelativePath { get; set; }

    public required string NewNormalizedRelativePath { get; set; }

    public long PreviousMetadataVersion { get; set; }

    public long NewMetadataVersion { get; set; }

    public long Size { get; set; }

    public required string Sha256 { get; set; }

    public DateTimeOffset RecordedAtUtc { get; set; }
}
