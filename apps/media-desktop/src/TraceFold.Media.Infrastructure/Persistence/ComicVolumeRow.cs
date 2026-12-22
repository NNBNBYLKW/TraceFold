namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class ComicVolumeRow
{
    public Guid AssetId { get; set; }

    public MediaAssetRow Asset { get; set; } = null!;

    public Guid? ActiveSourceVersionId { get; set; }

    public ComicSourceVersionRow? ActiveSourceVersion { get; set; }

    public required string VolumeState { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public ICollection<ComicSourceVersionRow> SourceVersions { get; } = [];

    public ICollection<ComicReconciliationRow> Reconciliations { get; } = [];
}
