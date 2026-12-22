using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed record AnalysisJobStoreDiagnostic(
    string Operation,
    Guid? OperationId,
    string? ReasonCode,
    bool WriteStarted,
    bool CommitStarted,
    AnalysisGrantExecutionDiagnostic? Failure);

internal interface IAnalysisJobStoreDiagnosticSink
{
    ValueTask ReceiveAsync(
        AnalysisJobStoreDiagnostic diagnostic,
        CancellationToken cancellationToken);
}

internal sealed record AnalysisJobStoreDiagnosticDeliveryFailure(
    AnalysisJobStoreDiagnostic Diagnostic,
    Exception Cause);

/// <summary>
/// Space-bound analysis job store. Every operation retains one exact
/// managed-space use; writes retain the same context and SQLite transaction
/// through replay lookup, current authorization, CAS, job/transition/ACK
/// mutation and commit.
/// </summary>
internal sealed partial class EfAnalysisJobStore(
    SpaceId spaceId,
    IAnalysisJobStoreDiagnosticSink diagnosticSink,
    IAnalysisGrantPersistenceSpaceGate? spaceGate = null,
    IAnalysisJobControlAuthorityGate? controlAuthorityGate = null,
    TimeProvider? timeProvider = null)
    : IAnalysisJobStore
{
    private const int MaximumInterruptedJobs = 512;
    private const int MaximumCoalescingCandidates = 32;

    private const string SpaceAccessUnavailable =
        "analysis.job.space_access_unavailable";
    private const string SpaceAccessInvalid =
        "analysis.job.space_access_invalid";
    private const string SpaceMismatch =
        "analysis.job.space_mismatch";
    private const string InvalidRequest =
        "analysis.job.invalid_request";
    private const string ReadUnknown =
        "analysis.job.read_unknown";
    private const string CrossSpaceJob =
        "analysis.job.cross_space";
    private const string InterruptedReadLimit =
        "analysis.job.interrupted_read_limit";
    private const string OperationReadUnknown =
        "analysis.job.operation_read_unknown";
    private const string OperationFamilyConflict =
        "analysis.persistence.duplicate_conflict";
    private const string CleanupUnknown =
        "analysis.job.cleanup_unknown";
    private const string CommitUnknown =
        "analysis.job.commit_unknown";
    private const string MutationUnknown =
        "analysis.job.mutation_unknown";
    private const string SourceGenerationMissing =
        "analysis.job.source_generation_missing";
    private const string SourceGenerationChanged =
        "analysis.job.source_generation_changed";
    private const string AuthorizationRejected =
        "analysis.job.authorization_rejected";
    private const string ClockInvalid =
        "analysis.job.clock_invalid";

    private readonly SpaceId _spaceId = spaceId.IsAssigned
        ? spaceId
        : throw new ArgumentException(
            "An assigned analysis space binding is required.",
            nameof(spaceId));
    private readonly IAnalysisGrantPersistenceSpaceGate? _spaceGate =
        spaceGate;
    private readonly IAnalysisJobControlAuthorityGate _controlAuthorityGate =
        controlAuthorityGate
            ?? MissingAnalysisJobControlAuthorityGate.Instance;
    private readonly bool _hasIndependentControlAuthorityGate =
        controlAuthorityGate is not null
        && controlAuthorityGate
            is not MissingAnalysisJobControlAuthorityGate;
    private readonly TimeProvider _timeProvider =
        timeProvider ?? TimeProvider.System;
    private readonly IAnalysisJobStoreDiagnosticSink _diagnosticSink =
        diagnosticSink
            ?? throw new ArgumentNullException(nameof(diagnosticSink));
    private readonly object _diagnosticDeliverySync = new();
    private AnalysisJobStoreDiagnosticDeliveryFailure?
        _lastDiagnosticDeliveryFailure;

    internal AnalysisJobStoreDiagnosticDeliveryFailure?
        LastDiagnosticDeliveryFailure
    {
        get
        {
            lock (_diagnosticDeliverySync)
            {
                return _lastDiagnosticDeliveryFailure;
            }
        }
    }

    public Task<AnalysisJobReadResult> FindAsync(
        Guid jobId,
        CancellationToken cancellationToken) =>
        ReadJobAsync(
            nameof(FindAsync),
            jobId,
            requireQueued: false,
            cancellationToken);

    public Task<AnalysisJobReadResult> FindQueuedAsync(
        Guid jobId,
        CancellationToken cancellationToken) =>
        ReadJobAsync(
            nameof(FindQueuedAsync),
            jobId,
            requireQueued: true,
            cancellationToken);

    public async Task<AnalysisInterruptedJobsResult> ReadInterruptedAsync(
        Guid spaceId,
        CancellationToken cancellationToken)
    {
        if (spaceId == Guid.Empty || spaceId != _spaceId.Value)
        {
            return InterruptedResult(
                AnalysisJobReadStatus.Unknown,
                SpaceMismatch);
        }

        return await ReadThroughSpaceAsync(
            nameof(ReadInterruptedAsync),
            spaceId,
            ReadUnknown,
            reason => InterruptedResult(
                AnalysisJobReadStatus.Unknown,
                reason),
            result => result.ReasonCode,
            async (context, token) =>
            {
                // Encoded timestamps are normalized UTC; order and bound in
                // SQLite without LINQ ordering a DateTimeOffset property.
                IQueryable<AnalysisJobPersistenceRow> query = context
                    .AnalysisJobs
                    .FromSqlInterpolated($"""
                        SELECT *
                        FROM "analysis_jobs"
                        WHERE "intent_space_id" = {_spaceId.Value}
                          AND "job_state" = 'interrupted'
                        ORDER BY "job_updated_at_utc", "job_id"
                        LIMIT {MaximumInterruptedJobs + 1}
                        """);
                AnalysisJobPersistenceRow[] rows =
                    await query.AsNoTracking().ToArrayAsync(token);
                if (rows.Length > MaximumInterruptedJobs)
                {
                    return InterruptedResult(
                        AnalysisJobReadStatus.Unknown,
                        InterruptedReadLimit);
                }
                if (rows.Any(row =>
                        row.AuthorizationSpaceId != _spaceId.Value))
                {
                    return InterruptedResult(
                        AnalysisJobReadStatus.Unknown,
                        CrossSpaceJob);
                }
                AnalysisJobSnapshot[] jobs = rows
                    .Select(AnalysisJobPersistenceRowCodec.Decode)
                    .ToArray();
                return new AnalysisInterruptedJobsResult(
                    AnalysisJobReadStatus.Found,
                    Array.AsReadOnly(jobs),
                    ReasonCode: null);
            },
            cancellationToken);
    }

    private Task<AnalysisJobReadResult> ReadJobAsync(
        string operationName,
        Guid jobId,
        bool requireQueued,
        CancellationToken cancellationToken)
    {
        if (jobId == Guid.Empty)
        {
            return Task.FromResult(
                JobRead(
                    AnalysisJobReadStatus.Unknown,
                    InvalidRequest));
        }

        return ReadThroughSpaceAsync(
            operationName,
            jobId,
            ReadUnknown,
            reason => JobRead(
                AnalysisJobReadStatus.Unknown,
                reason),
            result => result.ReasonCode,
            async (context, token) =>
            {
                AnalysisJobPersistenceRow? row = await context
                    .AnalysisJobs
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        value => value.JobId == jobId,
                        token);
                if (row is null)
                {
                    return JobRead(
                        AnalysisJobReadStatus.NotFound,
                        reasonCode: null);
                }
                if (row.IntentSpaceId != _spaceId.Value
                    || row.AuthorizationSpaceId != _spaceId.Value)
                {
                    return JobRead(
                        AnalysisJobReadStatus.Unknown,
                        CrossSpaceJob);
                }

                AnalysisJobSnapshot snapshot =
                    AnalysisJobPersistenceRowCodec.Decode(row);
                if (requireQueued
                    && snapshot.Job.State != AnalysisJobState.Queued)
                {
                    return JobRead(
                        AnalysisJobReadStatus.NotFound,
                        reasonCode: null);
                }
                return new AnalysisJobReadResult(
                    AnalysisJobReadStatus.Found,
                    snapshot,
                    ReasonCode: null);
            },
            cancellationToken);
    }

    private async Task<T> ReadThroughSpaceAsync<T>(
        string operationName,
        Guid? operationId,
        string fallbackReason,
        Func<string, T> unknown,
        Func<T, string?> resultReason,
        Func<MediaDesktopDbContext, CancellationToken, Task<T>> read,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(unknown);
        ArgumentNullException.ThrowIfNull(resultReason);
        ArgumentNullException.ThrowIfNull(read);

        var capture = new AnalysisGrantExecutionCapture();
        T result = unknown(fallbackReason);
        IAnalysisGrantPersistenceSpaceUse? spaceUse = null;
        IAnalysisGrantPersistenceContextUse? contextUse = null;
        try
        {
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> access =
                await AcquireSpaceUseAsync(
                    cancellationToken,
                    capture);
            spaceUse = access.Value;
            if (access.Status
                    != AnalysisGrantPersistenceGateStatus.Verified
                || spaceUse is null)
            {
                string reasonCode =
                    access.ReasonCode ?? SpaceAccessUnavailable;
                capture.ObservePrimary(reasonCode, cause: null);
                result = unknown(reasonCode);
            }
            else
            {
                contextUse =
                    await spaceUse.OpenContextAsync(cancellationToken);
                result = await read(
                    contextUse.Context,
                    cancellationToken);
            }
        }
        catch (OperationCanceledException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            capture.ObservePrimary(fallbackReason, exception);
            result = unknown(fallbackReason);
        }
        catch (Exception exception)
        {
            string reasonCode =
                UnknownReason(exception, fallbackReason);
            capture.ObservePrimary(reasonCode, exception);
            result = unknown(reasonCode);
        }
        finally
        {
            await TryDisposeAsync(
                contextUse,
                AnalysisGrantExecutionCleanupStage.ContextUse,
                capture);
            await TryDisposeAsync(
                spaceUse,
                AnalysisGrantExecutionCleanupStage.SpaceUse,
                capture);
        }

        if (capture.PrimaryCause is OperationCanceledException cancellation
            && cancellationToken.IsCancellationRequested
            && capture.CleanupFailures.Count == 0)
        {
            ExceptionDispatchInfo.Capture(cancellation).Throw();
        }
        ObserveReason(result, resultReason, capture);
        if (capture.CleanupFailures.Count > 0)
        {
            result = unknown(
                resultReason(result)
                    ?? capture.PrimaryCode
                    ?? CleanupUnknown);
        }
        await NotifyDiagnosticAsync(
            operationName,
            operationId,
            resultReason(result),
            capture);
        return result;
    }

    private async Task<T> ExecuteWriteAsync<T>(
        string operationName,
        Guid operationId,
        AnalysisJobOperationFamily operationFamily,
        bool requiresIndependentControlAuthority,
        string payloadFingerprint,
        Func<AnalysisJobAcknowledgementData, T> replay,
        Func<string, T> unknown,
        Func<string, T> unauthorized,
        Func<T, string?> resultReason,
        Func<
            IAnalysisGrantPersistenceSpaceUse,
            MediaDesktopDbContext,
            IDbContextTransaction,
            AnalysisGrantExecutionCapture,
            CancellationToken,
            Task<JobMutation<T>>> execute,
        CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(replay);
        ArgumentNullException.ThrowIfNull(unknown);
        ArgumentNullException.ThrowIfNull(unauthorized);
        ArgumentNullException.ThrowIfNull(resultReason);
        ArgumentNullException.ThrowIfNull(execute);

        var capture = new AnalysisGrantExecutionCapture();
        T result = unknown(MutationUnknown);
        try
        {
            result = await ExecuteWriteCoreAsync(
                operationId,
                operationFamily,
                requiresIndependentControlAuthority,
                payloadFingerprint,
                replay,
                unknown,
                unauthorized,
                resultReason,
                execute,
                capture,
                cancellationToken);
        }
        catch (OperationCanceledException exception)
            when (cancellationToken.IsCancellationRequested)
        {
            string reasonCode = capture.CommitStarted
                ? CommitUnknown
                : capture.WriteStarted
                    ? MutationUnknown
                    : ReadUnknown;
            capture.ObservePrimary(reasonCode, exception);
            if (!capture.WriteStarted
                && !capture.CommitStarted
                && capture.CleanupFailures.Count == 0)
            {
                ExceptionDispatchInfo.Capture(exception).Throw();
            }
            result = unknown(reasonCode);
        }
        catch (Exception exception)
        {
            string reasonCode = capture.CommitStarted
                ? CommitUnknown
                : capture.WriteStarted
                    ? MutationUnknown
                    : UnknownReason(exception, ReadUnknown);
            capture.ObservePrimary(reasonCode, exception);
            result = unknown(reasonCode);
        }

        if (capture.CleanupFailures.Count > 0)
        {
            string reasonCode;
            if (capture.CommitStarted)
            {
                reasonCode = CommitUnknown;
            }
            else if (capture.WriteStarted)
            {
                reasonCode = MutationUnknown;
            }
            else
            {
                reasonCode = resultReason(result)
                    ?? capture.PrimaryCode
                    ?? CleanupUnknown;
            }
            result = unknown(reasonCode);
        }
        await NotifyDiagnosticAsync(
            operationName,
            operationId,
            resultReason(result),
            capture);
        return result;
    }

    private async Task<T> ExecuteWriteCoreAsync<T>(
        Guid operationId,
        AnalysisJobOperationFamily operationFamily,
        bool requiresIndependentControlAuthority,
        string payloadFingerprint,
        Func<AnalysisJobAcknowledgementData, T> replay,
        Func<string, T> unknown,
        Func<string, T> unauthorized,
        Func<T, string?> resultReason,
        Func<
            IAnalysisGrantPersistenceSpaceUse,
            MediaDesktopDbContext,
            IDbContextTransaction,
            AnalysisGrantExecutionCapture,
            CancellationToken,
            Task<JobMutation<T>>> execute,
        AnalysisGrantExecutionCapture capture,
        CancellationToken cancellationToken)
        where T : class
    {
        AnalysisGrantPersistenceGateResult<
            IAnalysisGrantPersistenceSpaceUse> access =
            await AcquireSpaceUseAsync(cancellationToken, capture);
        if (access.Status == AnalysisGrantPersistenceGateStatus.Unauthorized)
        {
            return unauthorized(
                access.ReasonCode ?? SpaceAccessInvalid);
        }
        if (access.Status
                != AnalysisGrantPersistenceGateStatus.Verified
            || access.Value is not
                IAnalysisGrantPersistenceSpaceUse spaceUse)
        {
            return unknown(
                access.ReasonCode ?? SpaceAccessUnavailable);
        }

        await using var spaceScope =
            new AnalysisGrantExecutionScope<
                IAnalysisGrantPersistenceSpaceUse>(
                spaceUse,
                AnalysisGrantExecutionCleanupStage.SpaceUse,
                capture);
        await using var contextScope =
            new AnalysisGrantExecutionScope<
                IAnalysisGrantPersistenceContextUse>(
                await spaceUse.OpenContextAsync(cancellationToken),
                AnalysisGrantExecutionCleanupStage.ContextUse,
                capture);
        MediaDesktopDbContext context = contextScope.Value.Context;

        if (operationFamily == AnalysisJobOperationFamily.Publication
            && (context.Model.FindEntityType(
                    typeof(AnalysisJobAcknowledgementPersistenceRow))
                is null
                || context.Model.FindEntityType(
                    typeof(AnalysisJobPersistenceRow))
                is null))
        {
            return unknown(PublicationModelUnavailable);
        }

        AnalysisJobAcknowledgementData? historical =
            await ReadOperationAsync(
                context,
                operationId,
                cancellationToken);
        if (historical is not null)
        {
            T replayed = replay(historical);
            ObserveReason(replayed, resultReason, capture);
            return replayed;
        }
        if (requiresIndependentControlAuthority
            && !_hasIndependentControlAuthorityGate)
        {
            return unknown(
                MissingAnalysisJobControlAuthorityGate.UnavailableReason);
        }

        await using var transactionScope =
            new AnalysisGrantExecutionScope<IDbContextTransaction>(
                await context.Database.BeginTransactionAsync(
                    cancellationToken),
                AnalysisGrantExecutionCleanupStage.Transaction,
                capture);
        IDbContextTransaction transaction = transactionScope.Value;
        historical = await ReadOperationAsync(
            context,
            operationId,
            cancellationToken);
        if (historical is not null)
        {
            T replayed = replay(historical);
            ObserveReason(replayed, resultReason, capture);
            return replayed;
        }

        JobMutation<T> mutation = await execute(
            spaceUse,
            context,
            transaction,
            capture,
            cancellationToken);
        IAsyncDisposable? retainedAuthorization =
            mutation.RetainedAuthorization;
        try
        {
            if (mutation.Acknowledgement is
                JobAcknowledgementWrite acknowledgement)
            {
                AnalysisJobAcknowledgementPersistenceRow ackRow =
                    AnalysisJobOperationPersistenceRowCodec
                        .EncodeAcknowledgement(
                            operationId,
                            operationFamily,
                            payloadFingerprint,
                            acknowledgement.Snapshot?.Job.JobId,
                            acknowledgement.ResultStatus,
                            acknowledgement.ReasonCode,
                            acknowledgement.Snapshot,
                            acknowledgement.Publication,
                            createdAtUtc: acknowledgement.CreatedAtUtc);
                context.AnalysisJobAcknowledgements.Add(ackRow);
                capture.MarkWriteStarted();
                await context.SaveChangesAsync(cancellationToken);
                capture.MarkCommitStarted();
                await transaction.CommitAsync(cancellationToken);
            }
            ObserveReason(
                mutation.Result,
                resultReason,
                capture);
            return mutation.Result;
        }
        finally
        {
            await TryDisposeAsync(
                retainedAuthorization,
                AnalysisGrantExecutionCleanupStage.WriteAuthorization,
                capture);
        }
    }

    private async Task<AnalysisJobAcknowledgementData?>
        ReadOperationAsync(
            MediaDesktopDbContext context,
            Guid operationId,
            CancellationToken cancellationToken)
    {
        AnalysisJobAcknowledgementPersistenceRow? row = await context
            .AnalysisJobAcknowledgements
            .AsNoTracking()
            .SingleOrDefaultAsync(
                value => value.OperationId == operationId,
                cancellationToken);
        if (row is null)
        {
            return null;
        }

        AnalysisJobAcknowledgementData acknowledgement =
            AnalysisJobOperationPersistenceRowCodec
                .DecodeAcknowledgement(row);
        if (acknowledgement.Snapshot is AnalysisJobSnapshot snapshot
            && (snapshot.Job.Intent.SpaceId != _spaceId.Value
                || snapshot.Authorization.Target.SpaceId != _spaceId.Value))
        {
            throw new AnalysisPersistenceRowException(
                CrossSpaceJob,
                "Stored job acknowledgement belongs to another space.");
        }
        if (acknowledgement.Snapshot is null
            && acknowledgement.JobId is Guid jobId
            && !await context.AnalysisJobs
                .AsNoTracking()
                .AnyAsync(
                    job => job.JobId == jobId
                        && job.IntentSpaceId == _spaceId.Value
                        && job.AuthorizationSpaceId == _spaceId.Value,
                    cancellationToken))
        {
            throw new AnalysisPersistenceRowException(
                CrossSpaceJob,
                "Acknowledgement job identity is not in the bound space.");
        }
        return acknowledgement;
    }

    private async ValueTask<
        AnalysisGrantPersistenceGateResult<
            IAnalysisGrantPersistenceSpaceUse>>
        AcquireSpaceUseAsync(
            CancellationToken cancellationToken,
            AnalysisGrantExecutionCapture capture)
    {
        if (_spaceGate is null)
        {
            return AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>.Unknown(
                    SpaceAccessUnavailable);
        }

        try
        {
            return await AcquireValidatedAsync(
                _spaceGate.AcquireAsync(
                    _spaceId,
                    cancellationToken),
                ValidSpaceUse,
                SpaceAccessInvalid,
                capture,
                AnalysisGrantExecutionCleanupStage.SpaceUse);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            capture.ObservePrimary(
                SpaceAccessUnavailable,
                exception);
            return AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>.Unknown(
                    SpaceAccessUnavailable);
        }
    }

    private static async ValueTask<
        AnalysisGrantPersistenceGateResult<T>>
        AcquireValidatedAsync<T>(
            ValueTask<AnalysisGrantPersistenceGateResult<T>>
                acquisition,
            Func<T, bool> validate,
            string invalidReason,
            AnalysisGrantExecutionCapture capture,
            AnalysisGrantExecutionCleanupStage cleanupStage)
        where T : class, IAsyncDisposable
    {
        T? owned = null;
        try
        {
            AnalysisGrantPersistenceGateResult<T> result =
                await acquisition;
            if (result.Status
                == AnalysisGrantPersistenceGateStatus.Verified)
            {
                owned = result.Value;
                if (owned is null || !validate(owned))
                {
                    capture.ObservePrimary(
                        invalidReason,
                        cause: null);
                    return AnalysisGrantPersistenceGateResult<T>
                        .Unknown(invalidReason);
                }
                T accepted = owned;
                owned = null;
                return AnalysisGrantPersistenceGateResult<T>
                    .Verified(accepted);
            }

            if (result.Value is T rejected)
            {
                owned = rejected;
                capture.ObservePrimary(
                    result.ReasonCode ?? invalidReason,
                    cause: null);
                return AnalysisGrantPersistenceGateResult<T>
                    .Unknown(
                        result.ReasonCode ?? invalidReason);
            }
            return result;
        }
        finally
        {
            await TryDisposeAsync(owned, cleanupStage, capture);
        }
    }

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

    private static AnalysisJobReadResult JobRead(
        AnalysisJobReadStatus status,
        string? reasonCode) =>
        new(status, Snapshot: null, reasonCode);

    private static void ObserveReason<T>(
        T result,
        Func<T, string?> resultReason,
        AnalysisGrantExecutionCapture capture)
    {
        if (resultReason(result) is string reasonCode)
        {
            capture.ObservePrimary(reasonCode, cause: null);
        }
    }

    private async ValueTask NotifyDiagnosticAsync(
        string operationName,
        Guid? operationId,
        string? reasonCode,
        AnalysisGrantExecutionCapture capture)
    {
        AnalysisGrantExecutionDiagnostic? failure =
            capture.BuildDiagnostic(reasonCode ?? ReadUnknown);
        if (failure is null && reasonCode is null)
        {
            return;
        }

        var diagnostic = new AnalysisJobStoreDiagnostic(
            operationName,
            operationId,
            reasonCode,
            capture.WriteStarted,
            capture.CommitStarted,
            failure);
        try
        {
            await _diagnosticSink.ReceiveAsync(
                diagnostic,
                CancellationToken.None);
        }
        catch (Exception exception)
        {
            // Diagnostic delivery cannot replace the operation's business
            // result or its owned-resource cleanup facts. Keep the delivery
            // failure observable without creating a second result channel.
            lock (_diagnosticDeliverySync)
            {
                _lastDiagnosticDeliveryFailure =
                    new AnalysisJobStoreDiagnosticDeliveryFailure(
                        diagnostic,
                        exception);
            }
        }
    }

    private static AnalysisInterruptedJobsResult InterruptedResult(
        AnalysisJobReadStatus status,
        string? reasonCode) =>
        new(status, Array.Empty<AnalysisJobSnapshot>(), reasonCode);

    private static bool IsTrustedUtc(DateTimeOffset value) =>
        value != default && value.Offset == TimeSpan.Zero;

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

    private sealed record JobMutation<T>(
        T Result,
        JobAcknowledgementWrite? Acknowledgement,
        IAsyncDisposable? RetainedAuthorization = null)
        where T : class;

    private sealed record JobAcknowledgementWrite(
        string ResultStatus,
        AnalysisJobSnapshot? Snapshot,
        string? ReasonCode,
        DateTimeOffset CreatedAtUtc,
        AnalysisArtifactPublicationRecord? Publication = null);
}
