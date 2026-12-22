using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

/// <summary>
/// A one-shot append authorization bound to one request and retained until the
/// caller's revision+head transaction has committed or failed.
/// </summary>
internal interface IAnalysisManualAppendAuthorization : IAsyncDisposable
{
    AnalysisManualAppendRequest BoundRequest { get; }

    long ExpectedHeadRevision { get; }
}

/// <summary>
/// Dedicated mutation authority for manual revisions. The space gate only
/// supplies a retained database context and is not append authority.
/// </summary>
internal interface IAnalysisManualAppendAuthorityGate
{
    ValueTask<
        AnalysisGrantPersistenceGateResult<
            IAnalysisManualAppendAuthorization>>
        AuthorizeAsync(
            SpaceId expectedSpaceId,
            IAnalysisGrantPersistenceSpaceUse spaceUse,
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisManualAppendRequest request,
            DateTimeOffset trustedNowUtc,
            CancellationToken cancellationToken);
}

/// <summary>
/// No append-authority producer is registered in this source. Missing
/// authority must return Unknown and perform no write.
/// </summary>
internal sealed class MissingAnalysisManualAppendAuthorityGate
    : IAnalysisManualAppendAuthorityGate
{
    internal const string UnavailableReason =
        "analysis.manual.append_authority_unavailable";

    internal static MissingAnalysisManualAppendAuthorityGate Instance { get; } =
        new();

    private MissingAnalysisManualAppendAuthorityGate()
    {
    }

    public ValueTask<
        AnalysisGrantPersistenceGateResult<
            IAnalysisManualAppendAuthorization>>
        AuthorizeAsync(
            SpaceId expectedSpaceId,
            IAnalysisGrantPersistenceSpaceUse spaceUse,
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisManualAppendRequest request,
            DateTimeOffset trustedNowUtc,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spaceUse);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(
            AnalysisGrantPersistenceGateResult<
                IAnalysisManualAppendAuthorization>.Unknown(
                UnavailableReason));
    }
}
