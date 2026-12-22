using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal enum AnalysisGrantPersistenceGateStatus
{
    Unknown,
    Verified,
    Unauthorized
}

internal sealed class AnalysisGrantPersistenceGateResult<T>
    where T : class
{
    private AnalysisGrantPersistenceGateResult(
        AnalysisGrantPersistenceGateStatus status,
        T? value,
        string? reasonCode)
    {
        Status = status;
        Value = value;
        ReasonCode = reasonCode;
    }

    public AnalysisGrantPersistenceGateStatus Status { get; }

    public T? Value { get; }

    public string? ReasonCode { get; }

    internal static AnalysisGrantPersistenceGateResult<T> Verified(
        T value) =>
        new(
            AnalysisGrantPersistenceGateStatus.Verified,
            value,
            reasonCode: null);

    internal static AnalysisGrantPersistenceGateResult<T> Unauthorized(
        string reasonCode) =>
        new(
            AnalysisGrantPersistenceGateStatus.Unauthorized,
            value: null,
            reasonCode);

    internal static AnalysisGrantPersistenceGateResult<T> Unknown(
        string reasonCode) =>
        new(
            AnalysisGrantPersistenceGateStatus.Unknown,
            value: null,
            reasonCode);
}

/// <summary>
/// One provider-owned context life. Disposal applies the provider's real cleanup
/// sequence and is the only supported way to close the borrowed context.
/// </summary>
internal interface IAnalysisGrantPersistenceContextUse : IAsyncDisposable
{
    /// <summary>
    /// Borrowed context owned by this use. Callers must not dispose it directly;
    /// dispose this wrapper to apply the provider's actual cleanup sequence.
    /// </summary>
    MediaDesktopDbContext Context { get; }
}

/// <summary>
/// A real retained managed-space use. The provider must open the registered
/// space from its exact physical root, hold the genuine root claim lease, pin the
/// exact database-file RootIdentity, and expose contexts bound to that same
/// database connection. All of those resources remain live until this use is
/// disposed after the store's transaction has completed or failed.
/// </summary>
internal interface IAnalysisGrantPersistenceSpaceUse : IAsyncDisposable
{
    SpaceContext Context { get; }

    RootIdentity DatabaseIdentity { get; }

    IRootClaimLease ManagedLease { get; }

    ValueTask<IAnalysisGrantPersistenceContextUse> OpenContextAsync(
        CancellationToken cancellationToken);
}

/// <summary>
/// First explicit internal authority gate. Implementations must fail closed
/// unless an exact managed-space lease and database identity are available.
/// </summary>
internal interface IAnalysisGrantPersistenceSpaceGate
{
    ValueTask<
        AnalysisGrantPersistenceGateResult<
            IAnalysisGrantPersistenceSpaceUse>> AcquireAsync(
        SpaceId expectedSpaceId,
        CancellationToken cancellationToken);
}

internal interface IAnalysisGrantPersistenceCreateAuthorization
    : IAsyncDisposable
{
    AnalysisGrantCreateRequest BoundRequest { get; }
}

internal interface IAnalysisGrantPersistenceRevokeAuthorization
    : IAsyncDisposable
{
    AnalysisGrantRevokeRequest BoundRequest { get; }

    AnalysisGrantSourceGeneration ExpectedGeneration { get; }
}

/// <summary>
/// Second explicit internal authority gate. Each successful authorization binds
/// the exact create or revoke effect independently of the space-use gate and
/// remains live through the store's commit. No provider or default success is
/// supplied by this source. The store calls this gate after retained-space read
/// discovery and before opening its write transaction. The gate must use only
/// the passed retained space use and its verified facts or an independent
/// authority; it must not open a second connection/write transaction against the
/// same SQLite database, widen the database or lease identity, or await while
/// holding the registry's short synchronous lock.
/// </summary>
internal interface IAnalysisGrantPersistenceWriteGate
{
    ValueTask<
        AnalysisGrantPersistenceGateResult<
            IAnalysisGrantPersistenceCreateAuthorization>>
        AuthorizeCreateAsync(
            SpaceId expectedSpaceId,
            IAnalysisGrantPersistenceSpaceUse spaceUse,
            AnalysisGrantCreateRequest request,
            CancellationToken cancellationToken);

    ValueTask<
        AnalysisGrantPersistenceGateResult<
            IAnalysisGrantPersistenceRevokeAuthorization>>
        AuthorizeRevokeAsync(
            SpaceId expectedSpaceId,
            IAnalysisGrantPersistenceSpaceUse spaceUse,
            AnalysisGrantRevokeRequest request,
            CancellationToken cancellationToken);
}
