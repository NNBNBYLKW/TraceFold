namespace TraceFold.Media.Application.Comics;

public sealed record ComicBookmark(Guid Id, Guid PageId, double PageOffset, string? Label);
public sealed record ComicOrderSnapshot(Guid Id, long Sequence, ComicOrderKind Kind,
    IReadOnlyList<Guid> PageIds, bool Superseded);
public sealed record ComicSourceVersionState
{
    public ComicSourceVersionState(Guid SourceVersionId, ComicArchiveManifest? Manifest,
        ComicOrderKind OrderKind, IReadOnlyList<Guid> DisplayPageIds, long OrderVersion, long HistoryVersion,
        ComicProgress? Progress, IReadOnlyList<ComicBookmark> Bookmarks, IReadOnlyList<string> Issues)
        : this(Manifest is null ? null : ComicSourceManifest.FromArchive(Manifest), SourceVersionId,
            OrderKind, DisplayPageIds, OrderVersion, HistoryVersion, Progress, Bookmarks, Issues) { }
    private ComicSourceVersionState(ComicSourceManifest? manifest, Guid id, ComicOrderKind kind,
        IReadOnlyList<Guid> order, long orderVersion, long historyVersion, ComicProgress? progress,
        IReadOnlyList<ComicBookmark> bookmarks, IReadOnlyList<string> issues)
    {
        SourceVersionId = id; SourceManifest = manifest; OrderKind = kind; DisplayPageIds = order;
        OrderVersion = orderVersion; HistoryVersion = historyVersion; Progress = progress;
        Bookmarks = bookmarks; Issues = issues;
    }
    public Guid SourceVersionId { get; }
    public ComicSourceManifest? SourceManifest { get; }
    public ComicArchiveManifest? Manifest => SourceManifest?.Archive;
    public ComicSourceKind SourceKind => SourceManifest?.Kind ?? ComicSourceKind.Unknown;
    public ComicOrderKind OrderKind { get; }
    public IReadOnlyList<Guid> DisplayPageIds { get; }
    public long OrderVersion { get; }
    public long HistoryVersion { get; }
    public ComicProgress? Progress { get; }
    public IReadOnlyList<ComicBookmark> Bookmarks { get; }
    public IReadOnlyList<string> Issues { get; }
    /// <summary>Named common factory avoids ambiguous null-manifest legacy constructors.</summary>
    public static ComicSourceVersionState FromSource(Guid sourceVersionId, ComicSourceManifest? manifest,
        ComicOrderKind orderKind, IReadOnlyList<Guid> displayPageIds, long orderVersion, long historyVersion,
        ComicProgress? progress, IReadOnlyList<ComicBookmark> bookmarks, IReadOnlyList<string> issues) =>
        new(manifest, sourceVersionId, orderKind, displayPageIds, orderVersion, historyVersion,
            progress, bookmarks, issues);
}
public sealed record ComicMappingCandidate(Guid CurrentPageId, string MatchKind, int Confidence);
public sealed record ComicPageMappingFact(Guid PreviousPageId, Guid? SelectedCurrentPageId,
    string MatchKind, int Confidence, string ReviewState, IReadOnlyList<ComicMappingCandidate> Candidates,
    int CandidateCount, bool CandidatesTruncated);
public sealed record ComicCandidatePage(IReadOnlyList<ComicMappingCandidate> Candidates, int TotalCount, int Offset);
/// <summary>Receipt facts only, not evidence that the old binary still exists or is readable.</summary>
public sealed record ComicRetainedBackup(string RelativePath, long Length, string Sha256);
public sealed record ComicReconciliationFacts(Guid Id, Guid AssetId, Guid PreviousSourceVersionId,
    Guid CurrentSourceVersionId, string State, long DecisionVersion, ComicSourceVersionState Previous,
    IReadOnlyList<ComicPageMappingFact> Mappings, ComicRetainedBackup? RetainedBackup);

public enum ComicResolveMode { UseNaturalOrder, UseSourceOrder, MapPreviousOrder, Reject }
public sealed record ComicMappingDecision(Guid PreviousPageId, Guid? CurrentPageId, bool Accept);
/// <summary>All selected ids are checked under the same asset/source-version transaction.</summary>
public sealed record ComicResolveRequest(Guid ReconciliationId, Guid PreviousSourceVersionId,
    Guid CurrentSourceVersionId, string ExpectedCurrentSourceSha256, long ExpectedDecisionVersion,
    long ExpectedOrderVersion, long ExpectedProgressVersion, long ExpectedHistoryVersion,
    ComicResolveMode Mode, IReadOnlyList<ComicMappingDecision> Decisions,
    bool TransferProgress, bool TransferBookmarks, bool ConfirmWeakMappings);
