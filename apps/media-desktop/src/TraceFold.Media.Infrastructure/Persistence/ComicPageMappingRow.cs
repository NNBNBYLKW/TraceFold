namespace TraceFold.Media.Infrastructure.Persistence;

internal sealed class ComicPageMappingRow
{
    public Guid ReconciliationId { get; set; }

    public ComicReconciliationRow Reconciliation { get; set; } = null!;

    public Guid PreviousPageId { get; set; }

    public Guid PreviousSourceVersionId { get; set; }

    public ComicPageRow PreviousPage { get; set; } = null!;

    public Guid? SelectedCurrentPageId { get; set; }

    public Guid CurrentSourceVersionId { get; set; }

    public ComicPageRow? SelectedCurrentPage { get; set; }

    public required string MatchKind { get; set; }

    public int Confidence { get; set; }

    public required string ReviewState { get; set; }

    public bool CandidatesTruncated { get; set; }

    public ICollection<ComicPageMappingCandidateRow> Candidates { get; } = [];
}
