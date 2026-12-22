using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

/// <summary>
/// A successful control authorization is bound to one exact operation and is
/// retained until the caller's job transaction has committed or failed.
/// </summary>
internal interface IAnalysisJobControlAuthorization : IAsyncDisposable
{
    AnalysisJobControlRequest BoundRequest { get; }

    long ExpectedJobRevision { get; }
}

/// <summary>
/// Independent stop/recovery authority. Implementations must bind the exact
/// space, job, transition, purpose, authority revision, trusted time window and
/// operation payload before returning Verified. They may read through the
/// caller-provided context/transaction, but must not open a second SQLite
/// transaction, read content or publish an artifact.
/// </summary>
internal interface IAnalysisJobControlAuthorityGate
{
    ValueTask<
        AnalysisGrantPersistenceGateResult<
            IAnalysisJobControlAuthorization>>
        AuthorizeAsync(
            SpaceId expectedSpaceId,
            IAnalysisGrantPersistenceSpaceUse spaceUse,
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisJobSnapshot current,
            AnalysisJobControlRequest request,
            DateTimeOffset trustedNowUtc,
            CancellationToken cancellationToken);
}

/// <summary>
/// No control producer is registered in this source. Missing authority is an
/// Unknown write rejection, never an implicit allow.
/// </summary>
internal sealed class MissingAnalysisJobControlAuthorityGate
    : IAnalysisJobControlAuthorityGate
{
    internal const string UnavailableReason =
        "analysis.job.control_authority_unavailable";

    internal static MissingAnalysisJobControlAuthorityGate Instance { get; } =
        new();

    private MissingAnalysisJobControlAuthorityGate()
    {
    }

    public ValueTask<
        AnalysisGrantPersistenceGateResult<
            IAnalysisJobControlAuthorization>>
        AuthorizeAsync(
            SpaceId expectedSpaceId,
            IAnalysisGrantPersistenceSpaceUse spaceUse,
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisJobSnapshot current,
            AnalysisJobControlRequest request,
            DateTimeOffset trustedNowUtc,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spaceUse);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(
            AnalysisGrantPersistenceGateResult<
                IAnalysisJobControlAuthorization>.Unknown(
                UnavailableReason));
    }
}
