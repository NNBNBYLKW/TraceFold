namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class ComicReadingProgressRow
{
    public Guid SourceVersionId { get; set; }

    public ComicSourceVersionRow SourceVersion { get; set; } = null!;

    public Guid? CurrentPageId { get; set; }

    public ComicPageRow? CurrentPage { get; set; }

    public double PageOffset { get; set; }

    public bool IsCompleted { get; set; }

    public long ProgressVersion { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }
}
