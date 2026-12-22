using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal enum AnalysisManualTransactionReadStatus
{
    Found,
    KnownAbsent,
    ModelUnavailable,
    TransactionMismatch
}

internal sealed record AnalysisManualModelAvailability(
    bool IsAvailable,
    string? ReasonCode)
{
    internal static AnalysisManualModelAvailability Available() =>
        new(IsAvailable: true, ReasonCode: null);

    internal static AnalysisManualModelAvailability Unavailable() =>
        new(
            IsAvailable: false,
            AnalysisManualTransactionReader.ModelUnavailableReason);
}

internal sealed record AnalysisManualTransactionReadResult<T>(
    AnalysisManualTransactionReadStatus Status,
    T? Value,
    string? ReasonCode)
    where T : class
{
    internal static AnalysisManualTransactionReadResult<T> Found(T value) =>
        new(
            AnalysisManualTransactionReadStatus.Found,
            value,
            ReasonCode: null);

    internal static AnalysisManualTransactionReadResult<T> KnownAbsent() =>
        new(
            AnalysisManualTransactionReadStatus.KnownAbsent,
            Value: null,
            ReasonCode: null);

    internal static AnalysisManualTransactionReadResult<T> ModelUnavailable() =>
        new(
            AnalysisManualTransactionReadStatus.ModelUnavailable,
            Value: null,
            AnalysisManualTransactionReader.ModelUnavailableReason);

    internal static AnalysisManualTransactionReadResult<T>
        TransactionMismatch() =>
        new(
            AnalysisManualTransactionReadStatus.TransactionMismatch,
            Value: null,
            AnalysisManualTransactionReader.TransactionMismatchReason);
}

internal sealed record AnalysisManualTransactionState(
    AnalysisManualHead? Head,
    IReadOnlyList<AnalysisManualRevision> Revisions,
    string ManualStateFingerprint);

/// <summary>
/// Borrowed same-context read core. Every data entry validates the dormant
/// model registration and the caller's already-enlisted transaction before any
/// Set/query. This type never opens, owns, commits or disposes a context,
/// connection or transaction.
/// </summary>
internal static class AnalysisManualTransactionReader
{
    internal const string ModelUnavailableReason =
        "analysis.manual.model_unavailable";
    internal const string TransactionMismatchReason =
        "analysis.manual.transaction_mismatch";

    internal static AnalysisManualModelAvailability CheckModel(
        MediaDesktopDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        bool available =
            context.Model.FindEntityType(
                typeof(AnalysisManualHeadPersistenceRow)) is not null
            && context.Model.FindEntityType(
                typeof(AnalysisManualRevisionPersistenceRow)) is not null;
        return available
            ? AnalysisManualModelAvailability.Available()
            : AnalysisManualModelAvailability.Unavailable();
    }

    internal static async ValueTask<
        AnalysisManualTransactionReadResult<AnalysisManualHead>>
        ReadHeadAsync(
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisManualScope scope,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        AnalysisManualTransactionReadResult<AnalysisManualHead>?
            unavailable = CheckReadPrerequisites<AnalysisManualHead>(
                context,
                transaction);
        if (unavailable is not null)
            return unavailable;

        AnalysisManualTransactionState state = await ReadStateCoreAsync(
            context,
            scope,
            cancellationToken);
        return state.Head is null
            ? AnalysisManualTransactionReadResult<AnalysisManualHead>
                .KnownAbsent()
            : AnalysisManualTransactionReadResult<AnalysisManualHead>
                .Found(state.Head);
    }

    internal static async ValueTask<
        AnalysisManualTransactionReadResult<
            IReadOnlyList<AnalysisManualRevision>>>
        ReadHistoryAsync(
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisManualScope scope,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        AnalysisManualTransactionReadResult<
            IReadOnlyList<AnalysisManualRevision>>? unavailable =
            CheckReadPrerequisites<
                IReadOnlyList<AnalysisManualRevision>>(
                context,
                transaction);
        if (unavailable is not null)
            return unavailable;

        AnalysisManualTransactionState state = await ReadStateCoreAsync(
            context,
            scope,
            cancellationToken);
        return state.Revisions.Count == 0
            ? AnalysisManualTransactionReadResult<
                IReadOnlyList<AnalysisManualRevision>>.KnownAbsent()
            : AnalysisManualTransactionReadResult<
                IReadOnlyList<AnalysisManualRevision>>.Found(
                    state.Revisions);
    }

    internal static async ValueTask<
        AnalysisManualTransactionReadResult<AnalysisManualRevision>>
        FindRevisionAsync(
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            Guid revisionId,
            CancellationToken cancellationToken)
    {
        AnalysisPersistenceRowCodec.RequireGuid(
            revisionId,
            "manual.RevisionId");
        AnalysisManualTransactionReadResult<AnalysisManualRevision>?
            unavailable = CheckReadPrerequisites<AnalysisManualRevision>(
                context,
                transaction);
        if (unavailable is not null)
            return unavailable;

        AnalysisManualRevisionPersistenceRow? row = await context
            .Set<AnalysisManualRevisionPersistenceRow>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                value => value.RevisionId == revisionId,
                cancellationToken);
        if (row is null)
        {
            return AnalysisManualTransactionReadResult<
                AnalysisManualRevision>.KnownAbsent();
        }
        return AnalysisManualTransactionReadResult<AnalysisManualRevision>
            .Found(
                AnalysisManualPersistenceRowCodec.DecodeRevision(row));
    }

    internal static async ValueTask<
        AnalysisManualTransactionReadResult<AnalysisManualTransactionState>>
        ReadStateAsync(
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisManualScope scope,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        AnalysisManualTransactionReadResult<AnalysisManualTransactionState>?
            unavailable = CheckReadPrerequisites<
                AnalysisManualTransactionState>(
                context,
                transaction);
        if (unavailable is not null)
            return unavailable;

        AnalysisManualTransactionState state = await ReadStateCoreAsync(
            context,
            scope,
            cancellationToken);
        return AnalysisManualTransactionReadResult<
            AnalysisManualTransactionState>.Found(state);
    }

    private static async ValueTask<AnalysisManualTransactionState>
        ReadStateCoreAsync(
            MediaDesktopDbContext context,
            AnalysisManualScope scope,
            CancellationToken cancellationToken)
    {
        AnalysisManualHead? head = await ReadHeadCoreAsync(
            context,
            scope,
            cancellationToken);
        IReadOnlyList<AnalysisManualRevision> revisions =
            await ReadHistoryCoreAsync(
                context,
                scope,
                cancellationToken);
        ValidateHeadAndHistory(scope, head, revisions);
        return new(
            head,
            revisions,
            AnalysisManualStateFingerprint.Compute(scope, head));
    }

    private static AnalysisManualTransactionReadResult<T>?
        CheckReadPrerequisites<T>(
            MediaDesktopDbContext context,
            IDbContextTransaction transaction)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(transaction);
        if (!CheckModel(context).IsAvailable)
        {
            return AnalysisManualTransactionReadResult<T>
                .ModelUnavailable();
        }
        if (context.Database.CurrentTransaction is not
                IDbContextTransaction current
            || !ReferenceEquals(
                current.GetDbTransaction(),
                transaction.GetDbTransaction()))
        {
            return AnalysisManualTransactionReadResult<T>
                .TransactionMismatch();
        }
        return null;
    }

    private static async ValueTask<AnalysisManualHead?> ReadHeadCoreAsync(
        MediaDesktopDbContext context,
        AnalysisManualScope scope,
        CancellationToken cancellationToken)
    {
        LocatorColumns locator =
            AnalysisPersistenceRowCodec.EncodeLocator(scope.Locator);
        AnalysisManualHeadPersistenceRow? row = await context
            .Set<AnalysisManualHeadPersistenceRow>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                value =>
                    value.SpaceId == scope.SpaceId
                    && value.AssetId == scope.AssetId
                    && value.ArtifactKind == scope.Kind
                    && value.LocatorKind == locator.Kind
                    && value.LocatorData == locator.Data,
                cancellationToken);
        return row is null
            ? null
            : AnalysisManualPersistenceRowCodec.DecodeHead(row);
    }

    private static async ValueTask<IReadOnlyList<AnalysisManualRevision>>
        ReadHistoryCoreAsync(
            MediaDesktopDbContext context,
            AnalysisManualScope scope,
            CancellationToken cancellationToken)
    {
        LocatorColumns locator =
            AnalysisPersistenceRowCodec.EncodeLocator(scope.Locator);
        AnalysisManualRevisionPersistenceRow[] rows = await context
            .Set<AnalysisManualRevisionPersistenceRow>()
            .AsNoTracking()
            .Where(value =>
                value.ScopeSpaceId == scope.SpaceId
                && value.ScopeAssetId == scope.AssetId
                && value.ScopeKind == scope.Kind
                && value.ScopeLocatorKind == locator.Kind
                && value.ScopeLocatorData == locator.Data)
            .OrderBy(value => value.Revision)
            .ThenBy(value => value.RevisionId)
            .ToArrayAsync(cancellationToken);
        AnalysisManualRevision[] revisions = rows
            .Select(AnalysisManualPersistenceRowCodec.DecodeRevision)
            .ToArray();
        ValidateHistory(scope, revisions);
        return Array.AsReadOnly(revisions);
    }

    private static void ValidateHeadAndHistory(
        AnalysisManualScope scope,
        AnalysisManualHead? head,
        IReadOnlyList<AnalysisManualRevision> revisions)
    {
        if (head is null && revisions.Count != 0
            || head is not null
                && (revisions.Count == 0
                    || head.Scope != scope
                    || revisions[^1].Revision != head.Revision
                    || revisions[^1].RevisionId != head.RevisionId))
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Stored manual head and revision history disagree.");
        }
    }

    private static void ValidateHistory(
        AnalysisManualScope scope,
        IReadOnlyList<AnalysisManualRevision> revisions)
    {
        var priorIds = new HashSet<Guid>();
        for (int index = 0; index < revisions.Count; index++)
        {
            AnalysisManualRevision revision = revisions[index];
            if (revision.Scope != scope
                || revision.Revision != index + 1L
                || revision.SupersedesRevisionId == revision.RevisionId
                || !priorIds.Add(revision.RevisionId)
                || revision.SupersedesRevisionId is Guid supersedes
                    && !priorIds.Contains(supersedes))
            {
                throw AnalysisPersistenceRowCodec.Invalid(
                    "Stored manual revision history is incomplete or "
                    + "non-canonical.");
            }
        }
    }
}
