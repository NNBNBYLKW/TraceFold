namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class ComicPageMappingCandidateRow
{
    public Guid ReconciliationId { get; set; }

    public Guid PreviousPageId { get; set; }

    public Guid CurrentPageId { get; set; }

    public Guid CurrentSourceVersionId { get; set; }

    public ComicPageRow CurrentPage { get; set; } = null!;

    public int Rank { get; set; }

    public required string MatchKind { get; set; }

    public int Confidence { get; set; }
}
