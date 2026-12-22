namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class ComicOrderSnapshotRow
{
    public Guid Id { get; set; }

    public Guid SourceVersionId { get; set; }

    public ComicSourceVersionRow SourceVersion { get; set; } = null!;

    public long Sequence { get; set; }

    public required string DisplayPageIdsJson { get; set; }

    public required string OrderKind { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset? SupersededAtUtc { get; set; }
}
