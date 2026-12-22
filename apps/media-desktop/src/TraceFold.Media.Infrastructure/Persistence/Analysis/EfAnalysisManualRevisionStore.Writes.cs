using System.Runtime.ExceptionServices;
using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed partial class EfAnalysisManualRevisionStore
{
    private const string InvalidRevision =
        "analysis.manual.invalid_revision";
    private const string RevisionConflict =
        "analysis.manual.revision_conflict";
    private const string ClockInvalid =
        "analysis.manual.clock_invalid";
    private const string AppendAuthorityInvalid =
        "analysis.manual.append_authority_invalid";
    private const string AppendUnknown =
        "analysis.manual.append_unknown";
    private const string MutationUnknown =
        "analysis.manual.mutation_unknown";
    private const string CommitUnknown =
        "analysis.manual.commit_unknown";

    public async Task<AnalysisManualAppendResult> AppendIfHeadAsync(
        AnalysisManualAppendRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (HasRetainedManualCleanup())
        {
            return AppendResult(
                AnalysisManualAppendStatus.Unknown,
                revision: null,
                currentHead: null,
                CleanupUnknown);
        }
        if (request.Revision.Scope.SpaceId != _spaceId.Value)
        {
            return AppendResult(
                AnalysisManualAppendStatus.Unknown,
                revision: null,
                currentHead: null,
                SpaceMismatch);
        }
        if (!IsTrustedUtc(request.Revision.CreatedAtUtc))
        {
            return AppendResult(
                AnalysisManualAppendStatus.Unknown,
                revision: null,
                currentHead: null,
                InvalidRevision);
        }

        return await ExecuteAppendAsync(request, cancellationToken);
    }

    private async Task<AnalysisManualAppendResult> ExecuteAppendAsync(
        AnalysisManualAppendRequest request,
        CancellationToken cancellationToken)
    {
        var capture = new AnalysisGrantExecutionCapture();
        IAnalysisGrantPersistenceSpaceUse? spaceUse = null;
        IAnalysisGrantPersistenceContextUse? contextUse = null;
        IDbContextTransaction? transaction = null;
        DbConnection? borrowedConnection = null;
        var retainedCleanup = new RetainedManualCleanup();
        AnalysisManualAppendResult? result = null;
        Exception? primaryCause = null;
        bool canceled = false;
        try
        {
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> access =
                await AcquireSpaceUseAsync(
                    cancellationToken,
                    capture,
                    retainedCleanup);
            if (access.Status != AnalysisGrantPersistenceGateStatus.Verified
                || access.Value is not
                    IAnalysisGrantPersistenceSpaceUse acceptedSpace)
            {
                string reasonCode =
                    access.ReasonCode ?? SpaceAccessUnavailable;
                capture.ObservePrimary(reasonCode, cause: null);
                result = AppendResult(
                    AnalysisManualAppendStatus.Unknown,
                    revision: null,
                    currentHead: null,
                    reasonCode);
            }
            else
            {
                spaceUse = acceptedSpace;
                retainedCleanup.SpaceUse = spaceUse;
                contextUse =
                    await spaceUse.OpenContextAsync(cancellationToken);
                retainedCleanup.ContextUse = contextUse;
                MediaDesktopDbContext context = contextUse.Context;
                if (!ManualModelAvailable(context))
                {
                    capture.ObservePrimary(
                        ModelUnavailable,
                        cause: null);
                    result = AppendResult(
                        AnalysisManualAppendStatus.Unknown,
                        revision: null,
                        currentHead: null,
                        ModelUnavailable);
                }
                else
                {
                    transaction =
                        await context.Database.BeginTransactionAsync(
                            cancellationToken);
                    retainedCleanup.Transaction = transaction;
                    borrowedConnection =
                        context.Database.GetDbConnection();
                    retainedCleanup.Connection = borrowedConnection;
                    result = await AppendCoreAsync(
                        spaceUse,
                        context,
                        transaction,
                        request,
                        retainedCleanup,
                        capture,
                        cancellationToken);
                }
            }
        }
        catch (OperationCanceledException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            canceled = true;
            primaryCause = exception;
            string reasonCode = capture.CommitStarted
                ? CommitUnknown
                : capture.WriteStarted
                    ? MutationUnknown
                    : AppendUnknown;
            capture.ObservePrimary(reasonCode, exception);
            result = AppendResult(
                AnalysisManualAppendStatus.Unknown,
                revision: null,
                currentHead: null,
                reasonCode);
        }
        catch (Exception exception)
        {
            primaryCause = exception;
            string reasonCode = capture.CommitStarted
                ? CommitUnknown
                : capture.WriteStarted
                    ? MutationUnknown
                    : UnknownReason(exception, AppendUnknown);
            capture.ObservePrimary(reasonCode, exception);
            result = AppendResult(
                AnalysisManualAppendStatus.Unknown,
                revision: null,
                currentHead: null,
                reasonCode);
        }
        finally
        {
            bool transactionDisposed = await TryDisposeAsync(
                transaction,
                AnalysisGrantExecutionCleanupStage.Transaction,
                capture);
            bool transactionTerminalKnown = transactionDisposed;
            bool contextClosed = false;
            if (!transactionTerminalKnown)
            {
                contextClosed = await TryDisposeAsync(
                    contextUse,
                    AnalysisGrantExecutionCleanupStage.ContextUse,
                    capture);
                transactionTerminalKnown =
                    contextClosed
                    && CapturedConnectionClosed(borrowedConnection);
            }
            if (!transactionTerminalKnown)
            {
                retainedCleanup.RetainAfterCleanupFailure = true;
            }
            else if (!await TryDisposeAsync(
                    retainedCleanup.Authorization,
                    AnalysisGrantExecutionCleanupStage.WriteAuthorization,
                    capture))
            {
                // An unconfirmed authorization keeps the original chain live.
                retainedCleanup.RetainAfterCleanupFailure = true;
            }
            else
            {
                if (!contextClosed)
                {
                    contextClosed = await TryDisposeAsync(
                        contextUse,
                        AnalysisGrantExecutionCleanupStage.ContextUse,
                        capture);
                }
                if (!contextClosed
                    || !await TryDisposeAsync(
                        retainedCleanup.SpaceUse,
                        AnalysisGrantExecutionCleanupStage.SpaceUse,
                        capture))
                {
                    retainedCleanup.RetainAfterCleanupFailure = true;
                }
            }
        }

        if (canceled
            && !capture.WriteStarted
            && !capture.CommitStarted
            && capture.CleanupFailures.Count == 0)
        {
            ExceptionDispatchInfo.Capture(primaryCause!).Throw();
        }
        if (capture.CleanupFailures.Count > 0)
        {
            if (result is null
                || result.Status != AnalysisManualAppendStatus.Unknown)
            {
                result = AppendResult(
                    AnalysisManualAppendStatus.Unknown,
                    revision: null,
                    currentHead: null,
                    CleanupUnknown);
            }
        }
        result ??= AppendResult(
            AnalysisManualAppendStatus.Unknown,
            revision: null,
            currentHead: null,
            AppendUnknown);

        if (result.Status == AnalysisManualAppendStatus.Unknown)
        {
            string reasonCode = result.ReasonCode ?? AppendUnknown;
            AnalysisManualStoreFailure failure =
                Failure(
                    reasonCode,
                    primaryCause ?? capture.PrimaryCause,
                    capture);
            if (retainedCleanup.RetainAfterCleanupFailure)
            {
                RetainManualCleanup(retainedCleanup, failure);
            }
            else
            {
                RetainFailure(failure);
            }
        }
        return result;
    }

    private async Task<AnalysisManualAppendResult> AppendCoreAsync(
        IAnalysisGrantPersistenceSpaceUse spaceUse,
        MediaDesktopDbContext context,
        IDbContextTransaction transaction,
        AnalysisManualAppendRequest request,
        RetainedManualCleanup retainedCleanup,
        AnalysisGrantExecutionCapture capture,
        CancellationToken cancellationToken)
    {
        AnalysisManualTransactionReadResult<AnalysisManualRevision>
            historical =
                await AnalysisManualTransactionReader.FindRevisionAsync(
                    context,
                    transaction,
                    request.Revision.RevisionId,
                    cancellationToken);
        if (historical.Status
            == AnalysisManualTransactionReadStatus.Found)
        {
            if (historical.Value is not AnalysisManualRevision existing)
            {
                return AppendUnknownResult(
                    ReadUnknown,
                    capture);
            }
            if (!ExactRevision(existing, request.Revision))
            {
                return AppendResult(
                    AnalysisManualAppendStatus.Conflict,
                    revision: null,
                    currentHead: null,
                    RevisionConflict);
            }

            AnalysisManualTransactionReadResult<
                AnalysisManualTransactionState> replayState =
                await AnalysisManualTransactionReader.ReadStateAsync(
                    context,
                    transaction,
                    request.Revision.Scope,
                    cancellationToken);
            if (replayState.Status
                    != AnalysisManualTransactionReadStatus.Found
                || replayState.Value is not
                    AnalysisManualTransactionState acceptedReplay)
            {
                return AppendUnknownResult(
                    replayState.ReasonCode ?? ReadUnknown,
                    capture);
            }
            return AppendResult(
                AnalysisManualAppendStatus.Idempotent,
                existing,
                acceptedReplay.Head,
                reasonCode: null);
        }
        if (historical.Status
            != AnalysisManualTransactionReadStatus.KnownAbsent)
        {
            return AppendUnknownResult(
                historical.ReasonCode ?? ReadUnknown,
                capture);
        }
        if (!_hasAppendAuthorityGate)
        {
            return AppendUnknownResult(
                MissingAnalysisManualAppendAuthorityGate
                    .UnavailableReason,
                capture);
        }

        AnalysisManualTransactionReadResult<
            AnalysisManualTransactionState> stateRead =
            await AnalysisManualTransactionReader.ReadStateAsync(
                context,
                transaction,
                request.Revision.Scope,
                cancellationToken);
        if (stateRead.Status
                != AnalysisManualTransactionReadStatus.Found
            || stateRead.Value is not
                AnalysisManualTransactionState state)
        {
            return AppendUnknownResult(
                stateRead.ReasonCode ?? ReadUnknown,
                capture);
        }

        if (!ExpectedHeadMatches(request, state.Head)
            || !SupersedesPriorRevision(request, state.Revisions))
        {
            return AppendResult(
                AnalysisManualAppendStatus.Conflict,
                revision: null,
                state.Head,
                RevisionConflict);
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (!IsTrustedUtc(now)
            || request.Revision.CreatedAtUtc > now)
        {
            return AppendUnknownResult(ClockInvalid, capture);
        }

        AnalysisGrantPersistenceGateResult<
            IAnalysisManualAppendAuthorization> authorizationResult =
            await _appendAuthorityGate.AuthorizeAsync(
                _spaceId,
                spaceUse,
                context,
                transaction,
                request,
                now,
                cancellationToken);
        if (authorizationResult.Status
                != AnalysisGrantPersistenceGateStatus.Verified
            || authorizationResult.Value is not
                IAnalysisManualAppendAuthorization authorization)
        {
            return AppendUnknownResult(
                authorizationResult.ReasonCode
                    ?? MissingAnalysisManualAppendAuthorityGate
                        .UnavailableReason,
                capture);
        }

        retainedCleanup.Authorization = authorization;
        try
        {
            if (!ReferenceEquals(
                    authorization.BoundRequest,
                    request)
                || authorization.ExpectedHeadRevision
                    != request.ExpectedHeadRevision)
            {
                return AppendUnknownResult(
                    AppendAuthorityInvalid,
                    capture);
            }
        }
        catch (Exception exception)
        {
            capture.ObservePrimary(
                AppendAuthorityInvalid,
                exception);
            return AppendResult(
                AnalysisManualAppendStatus.Unknown,
                revision: null,
                currentHead: null,
                AppendAuthorityInvalid);
        }
        return await AddRevisionAndHeadAsync(
            context,
            transaction,
            request,
            state.Head,
            capture,
            cancellationToken);
    }

    private static async Task<AnalysisManualAppendResult>
        AddRevisionAndHeadAsync(
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisManualAppendRequest request,
            AnalysisManualHead? priorHead,
            AnalysisGrantExecutionCapture capture,
            CancellationToken cancellationToken)
    {
        if (!ManualModelAvailable(context))
        {
            return AppendUnknownResult(ModelUnavailable, capture);
        }
        if (!TransactionMatches(context, transaction))
        {
            return AppendUnknownResult(
                AnalysisManualTransactionReader
                    .TransactionMismatchReason,
                capture);
        }

        AnalysisManualRevision revision = request.Revision;
        var nextHead = new AnalysisManualHead(
            revision.Scope,
            revision.Revision,
            revision.RevisionId);
        LocatorColumns locator =
            AnalysisPersistenceRowCodec.EncodeLocator(
                revision.Scope.Locator);
        AnalysisManualHeadPersistenceRow? headRow = await context
            .Set<AnalysisManualHeadPersistenceRow>()
            .SingleOrDefaultAsync(
                value =>
                    value.SpaceId == revision.Scope.SpaceId
                    && value.AssetId == revision.Scope.AssetId
                    && value.ArtifactKind == revision.Scope.Kind
                    && value.LocatorKind == locator.Kind
                    && value.LocatorData == locator.Data,
                cancellationToken);

        if (priorHead is null)
        {
            if (headRow is not null)
            {
                return AppendResult(
                    AnalysisManualAppendStatus.Conflict,
                    revision: null,
                    currentHead: null,
                    RevisionConflict);
            }
        }
        else if (headRow is null
            || headRow.Revision != priorHead.Revision
            || headRow.RevisionId != priorHead.RevisionId)
        {
            return AppendResult(
                AnalysisManualAppendStatus.Conflict,
                revision: null,
                currentHead: null,
                RevisionConflict);
        }

        if (!ManualModelAvailable(context))
        {
            return AppendUnknownResult(ModelUnavailable, capture);
        }
        context.Set<AnalysisManualRevisionPersistenceRow>().Add(
            AnalysisManualPersistenceRowCodec.EncodeRevision(revision));

        if (!ManualModelAvailable(context)
            || !TransactionMatches(context, transaction))
        {
            return AppendUnknownResult(
                ManualModelAvailable(context)
                    ? AnalysisManualTransactionReader
                        .TransactionMismatchReason
                    : ModelUnavailable,
                capture);
        }
        AnalysisManualHeadPersistenceRow encodedHead =
            AnalysisManualPersistenceRowCodec.EncodeHead(nextHead);
        if (headRow is null)
        {
            context.Set<AnalysisManualHeadPersistenceRow>().Add(
                encodedHead);
        }
        else
        {
            headRow.Revision = encodedHead.Revision;
            headRow.RevisionId = encodedHead.RevisionId;
            headRow.RecordSha256 = encodedHead.RecordSha256;
        }

        capture.MarkWriteStarted();
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            capture.ObservePrimary(RevisionConflict, exception);
            return AppendResult(
                AnalysisManualAppendStatus.Conflict,
                revision: null,
                currentHead: null,
                RevisionConflict);
        }

        capture.MarkCommitStarted();
        await transaction.CommitAsync(cancellationToken);
        return AppendResult(
            AnalysisManualAppendStatus.Appended,
            revision,
            nextHead,
            reasonCode: null);
    }

    private static bool TransactionMatches(
        MediaDesktopDbContext context,
        IDbContextTransaction transaction) =>
        context.Database.CurrentTransaction is IDbContextTransaction current
        && ReferenceEquals(
            current.GetDbTransaction(),
            transaction.GetDbTransaction());

    private static bool ExpectedHeadMatches(
        AnalysisManualAppendRequest request,
        AnalysisManualHead? head) =>
        request.ExpectedHeadRevision == 0
            ? head is null
            : head is not null
                && head.Revision == request.ExpectedHeadRevision
                && head.RevisionId
                    == request.ExpectedHeadRevisionId;

    private static bool SupersedesPriorRevision(
        AnalysisManualAppendRequest request,
        IReadOnlyList<AnalysisManualRevision> history)
    {
        if (request.Revision.SupersedesRevisionId is not Guid supersedes)
        {
            return true;
        }
        return history.Any(
            revision =>
                revision.RevisionId == supersedes
                && revision.Revision < request.Revision.Revision);
    }

    private static bool ExactRevision(
        AnalysisManualRevision left,
        AnalysisManualRevision right) =>
        left.RevisionId == right.RevisionId
        && left.Scope.Equals(right.Scope)
        && left.CreatedAgainst.Equals(right.CreatedAgainst)
        && left.Kind == right.Kind
        && left.Revision == right.Revision
        && string.Equals(
            left.CanonicalValueJson,
            right.CanonicalValueJson,
            StringComparison.Ordinal)
        && string.Equals(
            left.ValueSha256,
            right.ValueSha256,
            StringComparison.Ordinal)
        && left.SupersedesRevisionId == right.SupersedesRevisionId
        && left.ExcludesMachineResult == right.ExcludesMachineResult
        && left.CreatedAtUtc == right.CreatedAtUtc;

    private static AnalysisManualAppendResult AppendUnknownResult(
        string reasonCode,
        AnalysisGrantExecutionCapture capture)
    {
        capture.ObservePrimary(reasonCode, cause: null);
        return AppendResult(
            AnalysisManualAppendStatus.Unknown,
            revision: null,
            currentHead: null,
            reasonCode);
    }

    private static AnalysisManualAppendResult AppendResult(
        AnalysisManualAppendStatus status,
        AnalysisManualRevision? revision,
        AnalysisManualHead? currentHead,
        string? reasonCode) =>
        new(status, revision, currentHead, reasonCode);

    /// <summary>
    /// Proves that the captured borrowed connection object is closed. This
    /// proves connection/transaction terminality only, never commit success.
    /// </summary>
    private static bool CapturedConnectionClosed(DbConnection? captured)
    {
        if (captured is null)
        {
            return false;
        }
        try
        {
            return captured.State == ConnectionState.Closed;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal sealed class RetainedManualCleanup
    {
        internal AnalysisManualStoreFailure? Failure { get; set; }

        internal IAnalysisManualAppendAuthorization? Authorization
        {
            get;
            set;
        }

        internal IDbContextTransaction? Transaction { get; set; }

        internal IAnalysisGrantPersistenceContextUse? ContextUse
        {
            get;
            set;
        }

        internal IAnalysisGrantPersistenceSpaceUse? SpaceUse { get; set; }

        internal DbConnection? Connection { get; set; }

        internal bool RetainAfterCleanupFailure { get; set; }
    }
}
