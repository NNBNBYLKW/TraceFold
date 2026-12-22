namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class ComicReconciliationRow
{
    public Guid Id { get; set; }

    public Guid ComicAssetId { get; set; }

    public ComicVolumeRow ComicVolume { get; set; } = null!;

    public Guid PreviousSourceVersionId { get; set; }

    public ComicSourceVersionRow PreviousSourceVersion { get; set; } = null!;

    public Guid CurrentSourceVersionId { get; set; }

    public ComicSourceVersionRow CurrentSourceVersion { get; set; } = null!;

    public Guid? IngestOperationId { get; set; }

    public IngestOperationRow? IngestOperation { get; set; }

    public required string State { get; set; }

    public long DecisionVersion { get; set; }

    public string? RetainedBackupRelativePath { get; set; }

    public long? RetainedBackupSize { get; set; }

    public string? RetainedBackupSha256 { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset? ResolvedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public ICollection<ComicPageMappingRow> PageMappings { get; } = [];
}
