using System.Runtime.ExceptionServices;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed record AnalysisManualStoreFailure(
    string Code,
    Exception? PrimaryCause,
    AnalysisGrantExecutionDiagnostic? Diagnostic);

internal sealed class AnalysisManualRevisionStoreException(
    AnalysisManualStoreFailure failure)
    : Exception(failure.Code, failure.PrimaryCause)
{
    internal AnalysisManualStoreFailure Failure { get; } = failure;
}

/// <summary>
/// Dormant space-bound manual revision store. It does not activate the manual
/// EF model, register DI or acquire mutation authority from the space gate.
/// </summary>
internal sealed partial class EfAnalysisManualRevisionStore(
    SpaceId spaceId,
    IAnalysisGrantPersistenceSpaceGate? spaceGate = null,
    IAnalysisManualAppendAuthorityGate? appendAuthorityGate = null,
    TimeProvider? timeProvider = null)
    : IAnalysisManualRevisionStore
{
    private const string SpaceAccessUnavailable =
        "analysis.manual.space_access_unavailable";
    private const string SpaceAccessInvalid =
        "analysis.manual.space_access_invalid";
    private const string SpaceMismatch =
        "analysis.manual.space_mismatch";
    private const string ModelUnavailable =
        "analysis.manual.persistence_model_unavailable";
    private const string ReadUnknown =
        "analysis.manual.read_unknown";
    private const string CleanupUnknown =
        "analysis.manual.cleanup_unknown";

    private readonly SpaceId _spaceId = spaceId.IsAssigned
        ? spaceId
        : throw new ArgumentException(
            "An assigned analysis space binding is required.",
            nameof(spaceId));
    private readonly IAnalysisGrantPersistenceSpaceGate? _spaceGate =
        spaceGate;
    private readonly IAnalysisManualAppendAuthorityGate _appendAuthorityGate =
        appendAuthorityGate
            ?? MissingAnalysisManualAppendAuthorityGate.Instance;
    private readonly bool _hasAppendAuthorityGate =
        appendAuthorityGate is not null
        && appendAuthorityGate
            is not MissingAnalysisManualAppendAuthorityGate;
    private readonly TimeProvider _timeProvider =
        timeProvider ?? TimeProvider.System;
    private readonly object _failureSync = new();
    private readonly List<RetainedManualCleanup>
        _retainedManualCleanups = [];
    private AnalysisManualStoreFailure? _lastFailure;

    internal AnalysisManualStoreFailure? LastFailure
    {
        get
        {
            lock (_failureSync)
            {
                return _lastFailure;
            }
        }
    }

    /// <summary>
    /// Exact manual-cleanup resources are retained here only when transaction,
    /// context or connection closure could not be proved. The store keeps those
    /// handles rooted; it does not claim they were released.
    /// </summary>
    internal IReadOnlyList<RetainedManualCleanup>
        RetainedManualCleanups
    {
        get
        {
            lock (_failureSync)
            {
                return Array.AsReadOnly(
                    _retainedManualCleanups.ToArray());
            }
        }
    }

    public async Task<IReadOnlyList<AnalysisManualRevision>> ReadAsync(
        AnalysisManualScope scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (HasRetainedManualCleanup())
        {
            throw new AnalysisManualRevisionStoreException(
                Failure(CleanupUnknown, primary: null, capture: null));
        }
        if (scope.SpaceId != _spaceId.Value)
        {
            throw new AnalysisManualRevisionStoreException(
                Failure(SpaceMismatch, primary: null, capture: null));
        }

        AnalysisManualReadOutcome outcome =
            await ReadStateAsync(scope, cancellationToken);
        if (outcome.State is AnalysisManualTransactionState state)
        {
            return state.Revisions;
        }

        AnalysisManualStoreFailure failure =
            outcome.Failure
            ?? Failure(ReadUnknown, primary: null, capture: null);
        RetainFailure(failure);
        throw new AnalysisManualRevisionStoreException(failure);
    }

    public async Task<AnalysisManualHeadResult> ReadHeadAsync(
        AnalysisManualScope scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (HasRetainedManualCleanup())
        {
            return HeadResult(
                AnalysisJobReadStatus.Unknown,
                CleanupUnknown);
        }
        if (scope.SpaceId != _spaceId.Value)
        {
            return HeadResult(
                AnalysisJobReadStatus.Unknown,
                SpaceMismatch);
        }

        AnalysisManualReadOutcome outcome =
            await ReadStateAsync(scope, cancellationToken);
        if (outcome.State is AnalysisManualTransactionState state)
        {
            return state.Head is AnalysisManualHead head
                ? new AnalysisManualHeadResult(
                    AnalysisJobReadStatus.Found,
                    head,
                    ReasonCode: null)
                : HeadResult(
                    AnalysisJobReadStatus.NotFound,
                    reasonCode: null);
        }

        AnalysisManualStoreFailure failure =
            outcome.Failure
            ?? Failure(ReadUnknown, primary: null, capture: null);
        RetainFailure(failure);
        return HeadResult(
            AnalysisJobReadStatus.Unknown,
            failure.Code);
    }

    private async Task<AnalysisManualReadOutcome> ReadStateAsync(
        AnalysisManualScope scope,
        CancellationToken cancellationToken)
    {
        var capture = new AnalysisGrantExecutionCapture();
        IAnalysisGrantPersistenceSpaceUse? spaceUse = null;
        IAnalysisGrantPersistenceContextUse? contextUse = null;
        IDbContextTransaction? transaction = null;
        DbConnection? borrowedConnection = null;
        var retainedCleanup = new RetainedManualCleanup();
        AnalysisManualTransactionState? state = null;
        string? reasonCode = null;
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
            if (access.Status == AnalysisGrantPersistenceGateStatus.Unauthorized)
            {
                reasonCode = access.ReasonCode ?? SpaceAccessUnavailable;
                capture.ObservePrimary(reasonCode, cause: null);
            }
            else if (access.Status
                    != AnalysisGrantPersistenceGateStatus.Verified
                || access.Value is not
                    IAnalysisGrantPersistenceSpaceUse acceptedSpace)
            {
                reasonCode = access.ReasonCode ?? SpaceAccessUnavailable;
                capture.ObservePrimary(reasonCode, cause: null);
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
                    reasonCode = ModelUnavailable;
                    capture.ObservePrimary(reasonCode, cause: null);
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
                    AnalysisManualTransactionReadResult<
                        AnalysisManualTransactionState> read =
                        await AnalysisManualTransactionReader
                            .ReadStateAsync(
                                context,
                                transaction,
                                scope,
                                cancellationToken);
                    if (read.Status
                            == AnalysisManualTransactionReadStatus.Found
                        && read.Value is AnalysisManualTransactionState
                            accepted)
                    {
                        state = accepted;
                    }
                    else
                    {
                        reasonCode = read.ReasonCode ?? ReadUnknown;
                        capture.ObservePrimary(reasonCode, cause: null);
                    }
                }
            }
        }
        catch (OperationCanceledException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            canceled = true;
            primaryCause = exception;
            reasonCode = ReadUnknown;
            capture.ObservePrimary(reasonCode, exception);
        }
        catch (Exception exception)
        {
            primaryCause = exception;
            reasonCode = UnknownReason(exception, ReadUnknown);
            capture.ObservePrimary(reasonCode, exception);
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

        if (canceled && capture.CleanupFailures.Count == 0)
        {
            ExceptionDispatchInfo.Capture(primaryCause!).Throw();
        }
        if (capture.CleanupFailures.Count > 0)
        {
            state = null;
            reasonCode ??= CleanupUnknown;
        }
        AnalysisManualStoreFailure? failure = state is null
            ? Failure(
                reasonCode ?? ReadUnknown,
                primaryCause ?? capture.PrimaryCause,
                capture)
            : null;
        if (failure is not null
            && retainedCleanup.RetainAfterCleanupFailure)
        {
            RetainManualCleanup(retainedCleanup, failure);
        }
        return new(
            state,
            failure);
    }

    private async ValueTask<
        AnalysisGrantPersistenceGateResult<
            IAnalysisGrantPersistenceSpaceUse>>
        AcquireSpaceUseAsync(
            CancellationToken cancellationToken,
            AnalysisGrantExecutionCapture capture,
            RetainedManualCleanup retainedCleanup)
    {
        if (_spaceGate is null)
        {
            return AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>.Unknown(
                    SpaceAccessUnavailable);
        }

        AnalysisGrantPersistenceGateResult<
            IAnalysisGrantPersistenceSpaceUse> result =
            await _spaceGate.AcquireAsync(
                _spaceId,
                cancellationToken);
        if (result.Status
                != AnalysisGrantPersistenceGateStatus.Verified
            || result.Value is not
                IAnalysisGrantPersistenceSpaceUse spaceUse)
        {
            if (result.Status
                == AnalysisGrantPersistenceGateStatus.Verified)
            {
                capture.ObservePrimary(
                    SpaceAccessInvalid,
                    cause: null);
                return AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceSpaceUse>.Unknown(
                        SpaceAccessInvalid);
            }
            return result;
        }

        retainedCleanup.SpaceUse = spaceUse;
        try
        {
            if (!ValidSpaceUse(spaceUse))
            {
                capture.ObservePrimary(
                    SpaceAccessInvalid,
                    cause: null);
                return AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceSpaceUse>.Unknown(
                        SpaceAccessInvalid);
            }
        }
        catch (Exception exception)
        {
            capture.ObservePrimary(
                SpaceAccessInvalid,
                exception);
            return AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>.Unknown(
                    SpaceAccessInvalid);
        }
        return AnalysisGrantPersistenceGateResult<
            IAnalysisGrantPersistenceSpaceUse>.Verified(spaceUse);
    }

    private static bool ManualModelAvailable(MediaDesktopDbContext context) =>
        context.Model.FindEntityType(
            typeof(AnalysisManualHeadPersistenceRow)) is not null
        && context.Model.FindEntityType(
            typeof(AnalysisManualRevisionPersistenceRow)) is not null;

    private bool ValidSpaceUse(
        IAnalysisGrantPersistenceSpaceUse use)
    {
        SpaceContext context = use.Context;
        IRootClaimLease lease = use.ManagedLease;
        return context is not null
            && use.DatabaseIdentity is not null
            && lease is not null
            && context.SpaceId == _spaceId
            && lease.Context.SpaceId == _spaceId
            && lease.Reference.SpaceId == _spaceId
            && lease.Context.DescriptorSha256
                == context.DescriptorSha256
            && lease.Reference.RootIdentity
                == context.DataRoot.Identity;
    }

    private static async ValueTask<bool> TryDisposeAsync(
        IAsyncDisposable? value,
        AnalysisGrantExecutionCleanupStage stage,
        AnalysisGrantExecutionCapture capture)
    {
        if (value is null)
        {
            return true;
        }
        try
        {
            await value.DisposeAsync();
            return true;
        }
        catch (Exception exception)
        {
            capture.AddCleanup(stage, exception);
            return false;
        }
    }

    private AnalysisManualStoreFailure Failure(
        string code,
        Exception? primary,
        AnalysisGrantExecutionCapture? capture)
    {
        AnalysisGrantExecutionDiagnostic? diagnostic =
            capture?.BuildDiagnostic(code);
        return new(
            code,
            primary ?? diagnostic?.PrimaryCause ?? capture?.PrimaryCause,
            diagnostic);
    }

    private void RetainFailure(AnalysisManualStoreFailure failure)
    {
        lock (_failureSync)
        {
            if (_retainedManualCleanups.Count != 0)
            {
                return;
            }
            _lastFailure = failure;
        }
    }

    private void RetainManualCleanup(
        RetainedManualCleanup cleanup,
        AnalysisManualStoreFailure failure)
    {
        lock (_failureSync)
        {
            if (_retainedManualCleanups.Contains(cleanup))
            {
                return;
            }
            cleanup.Failure = failure;
            bool firstRetention = _retainedManualCleanups.Count == 0;
            _retainedManualCleanups.Add(cleanup);
            if (firstRetention)
            {
                _lastFailure = failure;
            }
        }
    }

    private bool HasRetainedManualCleanup()
    {
        lock (_failureSync)
        {
            return _retainedManualCleanups.Count != 0;
        }
    }

    private static string UnknownReason(
        Exception exception,
        string fallbackReason) =>
        exception switch
        {
            AnalysisPersistenceRowException rowFailure => rowFailure.Code,
            AnalysisContractException contractFailure =>
                contractFailure.Code,
            _ => fallbackReason
        };

    private static AnalysisManualHeadResult HeadResult(
        AnalysisJobReadStatus status,
        string? reasonCode) =>
        new(status, Head: null, reasonCode);

    private static bool IsTrustedUtc(DateTimeOffset value) =>
        value != default && value.Offset == TimeSpan.Zero;

    private sealed record AnalysisManualReadOutcome(
        AnalysisManualTransactionState? State,
        AnalysisManualStoreFailure? Failure);
}
