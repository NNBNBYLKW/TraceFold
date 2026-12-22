namespace TraceFold.Media.Domain.Analysis;

public sealed record AnalysisGrantSourceGeneration
{
    public AnalysisGrantSourceGeneration(
        Guid spaceId,
        long sourceRevision,
        long restoreGeneration,
        long revocationGeneration)
    {
        if (spaceId == Guid.Empty
            || sourceRevision < 0
            || restoreGeneration <= 0
            || revocationGeneration < 0)
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidGrant);
        }
        SpaceId = spaceId;
        SourceRevision = sourceRevision;
        RestoreGeneration = restoreGeneration;
        RevocationGeneration = revocationGeneration;
    }

    public Guid SpaceId { get; }

    public long SourceRevision { get; }

    public long RestoreGeneration { get; }

    public long RevocationGeneration { get; }
}

public sealed record AnalysisManualHead
{
    public AnalysisManualHead(
        AnalysisManualScope scope,
        long revision,
        Guid revisionId)
    {
        if (scope is null
            || revision <= 0
            || revisionId == Guid.Empty)
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidManualRevision);
        }
        Scope = scope;
        Revision = revision;
        RevisionId = revisionId;
    }

    public AnalysisManualScope Scope { get; }

    public long Revision { get; }

    public Guid RevisionId { get; }
}
