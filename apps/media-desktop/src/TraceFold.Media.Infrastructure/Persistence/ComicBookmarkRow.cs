namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class ComicBookmarkRow
{
    public Guid Id { get; set; }

    public Guid SourceVersionId { get; set; }

    public ComicSourceVersionRow SourceVersion { get; set; } = null!;

    public Guid PageId { get; set; }

    public ComicPageRow Page { get; set; } = null!;

    public double PageOffset { get; set; }

    public string? Label { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }
}
