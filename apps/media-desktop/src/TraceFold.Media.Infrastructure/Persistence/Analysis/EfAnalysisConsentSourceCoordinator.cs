using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal enum AnalysisConsentSourceCommitStatus
{
    Committed,
    HistoricalReplay,
    Rejected,
    Unknown
}

internal enum AnalysisConsentSourceCleanupStage
{
    Transaction,
    ContextUse,
    SpaceUse
}

internal sealed record AnalysisConsentSourceCleanupFailure(
    AnalysisConsentSourceCleanupStage Stage,
    Exception Cause);

internal sealed record AnalysisConsentSourceDiagnostic(
    string PrimaryCode,
    Exception? PrimaryCause,
    IReadOnlyList<AnalysisConsentSourceCleanupFailure> CleanupFailures);

internal sealed record AnalysisConsentSourceCommitResult
{
    private AnalysisConsentSourceCommitResult(
        AnalysisConsentSourceCommitStatus status,
        Guid operationId,
        string? reasonCode,
        AnalysisConsentOperationReceipt? receipt,
        AnalysisConsentSourceDiagnostic? diagnostic)
    {
        Status = status;
        OperationId = operationId;
        ReasonCode = reasonCode;
        Receipt = receipt;
        Diagnostic = diagnostic;
    }

    public AnalysisConsentSourceCommitStatus Status { get; }

    public Guid OperationId { get; }

    public string? ReasonCode { get; }

    public AnalysisConsentOperationReceipt? Receipt { get; }

    public AnalysisConsentSourceDiagnostic? Diagnostic { get; }

    internal static AnalysisConsentSourceCommitResult Committed(
        Guid operationId,
        AnalysisConsentOperationReceipt receipt) =>
        WithReceipt(
            AnalysisConsentSourceCommitStatus.Committed,
            operationId,
            receipt);

    internal static AnalysisConsentSourceCommitResult HistoricalReplay(
        Guid operationId,
        AnalysisConsentOperationReceipt receipt) =>
        WithReceipt(
            AnalysisConsentSourceCommitStatus.HistoricalReplay,
            operationId,
            receipt);

    internal static AnalysisConsentSourceCommitResult Rejected(
        Guid operationId,
        string reasonCode,
        AnalysisConsentSourceDiagnostic? diagnostic = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        return new(
            AnalysisConsentSourceCommitStatus.Rejected,
            operationId,
            reasonCode,
            receipt: null,
            diagnostic: diagnostic);
    }

    internal static AnalysisConsentSourceCommitResult Unknown(
        Guid operationId,
        string reasonCode,
        AnalysisConsentSourceDiagnostic? diagnostic = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        return new(
            AnalysisConsentSourceCommitStatus.Unknown,
            operationId,
            reasonCode,
            receipt: null,
            diagnostic: diagnostic);
    }

    private static AnalysisConsentSourceCommitResult WithReceipt(
        AnalysisConsentSourceCommitStatus status,
        Guid operationId,
        AnalysisConsentOperationReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (receipt.OperationId != operationId)
        {
            throw new ArgumentException(
                "Result and receipt operation IDs must match.",
                nameof(receipt));
        }
        return new(
            status,
            operationId,
            reasonCode: null,
            receipt: receipt,
            diagnostic: null);
    }
}

internal sealed class EfAnalysisConsentSourceCoordinator
{
    private const string SpaceAccessUnavailable =
        "analysis.consent.persistence.space_unavailable";
    private const string SpaceAccessInvalid =
        "analysis.consent.persistence.space_invalid";
    private const string SpaceMismatch =
        "analysis.consent.persistence.space_mismatch";
    private const string SpaceChanged =
        "analysis.consent.persistence.space_changed";
    private const string OperationUnknown =
        "analysis.consent.persistence.operation_unknown";
    private const string CrossSpace =
        "analysis.consent.persistence.cross_space";
    private const string GenerationUnknown =
        "analysis.consent.persistence.generation_unknown";
    private const string HeadUnknown =
        "analysis.consent.persistence.head_unknown";
    private const string TargetUnknown =
        "analysis.consent.persistence.target_unknown";
    private const string ReadUnknown =
        "analysis.consent.persistence.read_unknown";
    private const string CleanupUnknown =
        "analysis.consent.persistence.cleanup_unknown";
    private const string MutationUnknown =
        "analysis.consent.persistence.mutation_unknown";
    private const string CommitUnknown =
        "analysis.consent.persistence.commit_unknown";
    private const string ShapeUnsupported =
        "analysis.consent.persistence.consumer_unsupported";
    private const string ReviewedConsumed =
        "analysis.consent.command.review_consumed";
    private const string ReviewedClockRegression =
        "analysis.consent.command.clock_regression";
    private const string ReviewedMismatch =
        "analysis.consent.command.review_mismatch";

    private readonly SpaceId _spaceId;
    private readonly IAnalysisGrantPersistenceSpaceGate _spaceGate;
    private readonly TimeProvider _timeProvider;

    internal EfAnalysisConsentSourceCoordinator(
        SpaceId spaceId,
        IAnalysisGrantPersistenceSpaceGate spaceGate,
        TimeProvider? timeProvider = null)
    {
        if (!spaceId.IsAssigned)
        {
            throw new ArgumentException(
                "An assigned consent space binding is required.",
                nameof(spaceId));
        }
        _spaceId = spaceId;
        _spaceGate = spaceGate
            ?? throw new ArgumentNullException(nameof(spaceGate));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    internal ValueTask<AnalysisConsentSourceCommitResult> ConfirmAsync(
        AnalysisConsentConfirmationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Source.SpaceId != _spaceId.Value)
        {
            return ValueTask.FromResult(
                AnalysisConsentSourceCommitResult.Rejected(
                    request.OperationId,
                    SpaceMismatch));
        }
        if (!SupportedConfirmation(request))
        {
            return ValueTask.FromResult(
                AnalysisConsentSourceCommitResult.Rejected(
                    request.OperationId,
                    ShapeUnsupported));
        }
        return ExecuteAsync(
            request.Source,
            request.OperationId,
            null,
            (context, operationRead, mutation, cancellationToken) =>
                ConfirmCoreAsync(
                    context,
                    request,
                    operationRead,
                    mutation,
                    cancellationToken),
            cancellationToken);
    }

    internal ValueTask<AnalysisConsentSourceCommitResult> WithdrawAsync(
        AnalysisConsentWithdrawalRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Source.SpaceId != _spaceId.Value)
        {
            return ValueTask.FromResult(
                AnalysisConsentSourceCommitResult.Rejected(
                    request.OperationId,
                    SpaceMismatch));
        }
        if (request.Source.Kind
            != AnalysisGrantSourceKind.ExplicitAssetSelection)
        {
            return ValueTask.FromResult(
                AnalysisConsentSourceCommitResult.Rejected(
                    request.OperationId,
                    ShapeUnsupported));
        }
        return ExecuteAsync(
            request.Source,
            request.OperationId,
            null,
            (context, operationRead, mutation, cancellationToken) =>
                WithdrawCoreAsync(
                    context,
                    request,
                    operationRead,
                    mutation,
                    cancellationToken),
            cancellationToken);
    }

    internal ValueTask<AnalysisConsentSourceCommitResult>
        ConfirmReviewedAsync(
            AnalysisConsentReviewedSubmission submission,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(submission);
        if (!submission.TryConsume())
        {
            return ValueTask.FromResult(
                AnalysisConsentSourceCommitResult.Rejected(
                    submission.Request.OperationId,
                    ReviewedConsumed));
        }
        if (submission.Request.Source.SpaceId != _spaceId.Value
            || submission.ExpectedBinding.SpaceId != _spaceId.Value)
        {
            return ValueTask.FromResult(
                AnalysisConsentSourceCommitResult.Rejected(
                    submission.Request.OperationId,
                    SpaceMismatch));
        }
        return ExecuteAsync(
            submission.Request.Source,
            submission.Request.OperationId,
            submission.ExpectedBinding,
            (context, operationRead, mutation, cancellationToken) =>
                ConfirmReviewedCoreAsync(
                    context,
                    submission,
                    operationRead,
                    mutation,
                    cancellationToken),
            cancellationToken);
    }

    private async ValueTask<AnalysisConsentSourceCommitResult>
        ExecuteAsync(
            AnalysisConsentSourceKey source,
            Guid operationId,
            AnalysisConsentExpectedSpaceBinding? expectedSpaceBinding,
            Func<
                MediaDesktopDbContext,
                AnalysisConsentOperationReadResult,
                MutationState,
                CancellationToken,
                ValueTask<AnalysisConsentSourceCommitResult>> body,
            CancellationToken cancellationToken)
    {
        var mutation = new MutationState();
        var cleanupFailures =
            new List<AnalysisConsentSourceCleanupFailure>(3);
        IAnalysisGrantPersistenceSpaceUse? spaceUse = null;
        IAnalysisGrantPersistenceContextUse? contextUse = null;
        IDbContextTransaction? transaction = null;
        AnalysisConsentSourceCommitResult? result = null;
        Exception? primaryCause = null;
        string? primaryCode = null;
        try
        {
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse> access =
                await _spaceGate.AcquireAsync(
                    _spaceId,
                    cancellationToken);
            spaceUse = access.Value;
            if (access.Status
                != AnalysisGrantPersistenceGateStatus.Verified)
            {
                result = AnalysisConsentSourceCommitResult.Unknown(
                    operationId,
                    access.ReasonCode ?? SpaceAccessUnavailable);
            }
            else if (spaceUse is null || !ValidSpaceUse(spaceUse))
            {
                result = AnalysisConsentSourceCommitResult.Unknown(
                    operationId,
                    SpaceAccessInvalid);
            }
            else if (expectedSpaceBinding is not null
                && !MatchesExpectedBinding(
                    spaceUse,
                    expectedSpaceBinding))
            {
                result = AnalysisConsentSourceCommitResult.Unknown(
                    operationId,
                    SpaceChanged);
            }
            else
            {
                contextUse =
                    await spaceUse.OpenContextAsync(cancellationToken);
                MediaDesktopDbContext context = contextUse.Context;
                transaction =
                    await context.Database.BeginTransactionAsync(
                        cancellationToken);

                AnalysisConsentOperationReadResult operationRead =
                    await ReadOperationAsync(
                        context,
                        source.SpaceId,
                        operationId,
                        cancellationToken);
                result = await body(
                    context,
                    operationRead,
                    mutation,
                    cancellationToken);
                if (result.Status
                    == AnalysisConsentSourceCommitStatus.Committed)
                {
                    mutation.CommitStarted = true;
                    await transaction.CommitAsync(cancellationToken);
                }
            }
        }
        catch (Exception exception)
        {
            primaryCause = exception;
            primaryCode = exception is OperationCanceledException
                    && cancellationToken.IsCancellationRequested
                ? mutation.CommitStarted
                    ? CommitUnknown
                    : mutation.WriteStarted
                        ? MutationUnknown
                        : ReadUnknown
                : mutation.CommitStarted
                    ? CommitUnknown
                    : mutation.WriteStarted
                        ? MutationUnknown
                        : ReadUnknown;
        }
        finally
        {
            await TryDisposeAsync(
                transaction,
                AnalysisConsentSourceCleanupStage.Transaction,
                cleanupFailures);
            await TryDisposeAsync(
                contextUse,
                AnalysisConsentSourceCleanupStage.ContextUse,
                cleanupFailures);
            await TryDisposeAsync(
                spaceUse,
                AnalysisConsentSourceCleanupStage.SpaceUse,
                cleanupFailures);
        }

        if (primaryCause is OperationCanceledException
            && cancellationToken.IsCancellationRequested
            && !mutation.WriteStarted
            && cleanupFailures.Count == 0)
        {
            ExceptionDispatchInfo.Capture(primaryCause).Throw();
        }

        if (cleanupFailures.Count > 0)
        {
            IReadOnlyList<AnalysisConsentSourceCleanupFailure>
                secondaryFailures = Array.AsReadOnly(cleanupFailures.ToArray());
            if (result?.Diagnostic
                is AnalysisConsentSourceDiagnostic priorDiagnostic)
            {
                primaryCause =
                    priorDiagnostic.PrimaryCause ?? primaryCause;
                primaryCode = priorDiagnostic.PrimaryCode;
                secondaryFailures = Array.AsReadOnly(
                    priorDiagnostic.CleanupFailures
                        .Concat(cleanupFailures)
                        .ToArray());
            }
            else if (primaryCause is null
                && result?.ReasonCode is not null)
            {
                primaryCode ??= result.ReasonCode;
            }
            else if (primaryCause is null)
            {
                primaryCause = cleanupFailures[0].Cause;
                primaryCode = CleanupUnknown;
                secondaryFailures = Array.AsReadOnly(
                    cleanupFailures.Skip(1).ToArray());
            }
            string reasonCode = mutation.CommitStarted
                ? CommitUnknown
                : mutation.WriteStarted
                    ? MutationUnknown
                    : result?.ReasonCode ?? primaryCode ?? CleanupUnknown;
            return AnalysisConsentSourceCommitResult.Unknown(
                operationId,
                reasonCode,
                new AnalysisConsentSourceDiagnostic(
                    primaryCode ?? reasonCode,
                    primaryCause,
                    secondaryFailures));
        }

        if (primaryCause is not null)
        {
            string reasonCode = mutation.CommitStarted
                ? CommitUnknown
                : mutation.WriteStarted
                    ? MutationUnknown
                    : primaryCode ?? ReadUnknown;
            return AnalysisConsentSourceCommitResult.Unknown(
                operationId,
                reasonCode,
                new AnalysisConsentSourceDiagnostic(
                    primaryCode ?? reasonCode,
                    primaryCause,
                    Array.Empty<AnalysisConsentSourceCleanupFailure>()));
        }

        return result
            ?? AnalysisConsentSourceCommitResult.Unknown(
                operationId,
                OperationUnknown);
    }

    private async ValueTask<AnalysisConsentSourceCommitResult>
        ConfirmReviewedCoreAsync(
            MediaDesktopDbContext context,
            AnalysisConsentReviewedSubmission submission,
            AnalysisConsentOperationReadResult operationRead,
            MutationState mutation,
            CancellationToken cancellationToken)
    {
        AnalysisConsentConfirmationRequest request = submission.Request;
        if (operationRead.Status != AnalysisConsentReadStatus.KnownAbsent)
        {
            AnalysisConsentConfirmationDecision replay =
                AnalysisConsentSourceRules.Confirm(
                    request,
                    operationRead,
                    AnalysisGenerationCurrentReadResult.Unknown(
                        GenerationUnknown),
                    AnalysisConsentSourceHeadReadResult.Unknown(
                        HeadUnknown),
                    [],
                    default);
            return MapConfirmation(replay, request.OperationId);
        }

        AnalysisConsentCurrentReviewRead current =
            await AnalysisConsentCommandPreviewReader.ReadAsync(
                context,
                request.Source,
                submission.Selections,
                cancellationToken);
        if (current.Status != AnalysisConsentPreviewReadStatus.Ready)
        {
            string fallbackReason =
                current.Status == AnalysisConsentPreviewReadStatus.Rejected
                    ? AnalysisConsentSourceCode.StaleSelection
                    : TargetUnknown;
            string reasonCode = current.ReasonCode ?? fallbackReason;
            AnalysisConsentSourceDiagnostic? diagnostic =
                current.PrimaryCause is null
                    ? null
                    : new AnalysisConsentSourceDiagnostic(
                        reasonCode,
                        current.PrimaryCause,
                        Array.Empty<AnalysisConsentSourceCleanupFailure>());
            return current.Status
                == AnalysisConsentPreviewReadStatus.Rejected
                ? AnalysisConsentSourceCommitResult.Rejected(
                    request.OperationId,
                    reasonCode,
                    diagnostic)
                : AnalysisConsentSourceCommitResult.Unknown(
                    request.OperationId,
                    reasonCode,
                    diagnostic);
        }

        AnalysisConsentReview review = submission.Review;
        if (current.GenerationRead.Generation
                is not AnalysisGrantSourceGeneration generation
            || generation != review.ExpectedGeneration)
        {
            return AnalysisConsentSourceCommitResult.Rejected(
                request.OperationId,
                AnalysisConsentSourceCode.StaleGeneration);
        }

        AnalysisConsentSourceHead? currentHead =
            current.HeadRead.Head;
        long currentAuthorizationRevision =
            currentHead?.AuthorizationRevision ?? 0;
        AnalysisConsentHeadState? currentHeadState =
            currentHead?.State;
        if (currentHeadState != review.CurrentHeadState
            || currentAuthorizationRevision
                != review.ExpectedAuthorizationRevision)
        {
            return AnalysisConsentSourceCommitResult.Rejected(
                request.OperationId,
                AnalysisConsentSourceCode.RevisionConflict);
        }
        if (!ReviewedTargetsMatch(
                submission.Targets,
                current.Targets)
            || !review.Targets.SequenceEqual(current.ReviewTargets))
        {
            return AnalysisConsentSourceCommitResult.Rejected(
                request.OperationId,
                AnalysisConsentSourceCode.StaleSelection);
        }
        if (request.TimePolicy != review.TimePolicy)
        {
            return AnalysisConsentSourceCommitResult.Unknown(
                request.OperationId,
                ReviewedMismatch);
        }

        DateTimeOffset evaluatedAtUtc = _timeProvider.GetUtcNow();
        if (evaluatedAtUtc == default
            || evaluatedAtUtc.Offset != TimeSpan.Zero)
        {
            return AnalysisConsentSourceCommitResult.Unknown(
                request.OperationId,
                AnalysisConsentSourceCode.Unknown);
        }
        if (evaluatedAtUtc < review.ObservedAtUtc)
        {
            return AnalysisConsentSourceCommitResult.Unknown(
                request.OperationId,
                ReviewedClockRegression);
        }

        AnalysisConsentConfirmationDecision decision =
            AnalysisConsentSourceRules.Confirm(
                request,
                operationRead,
                current.GenerationRead,
                current.HeadRead,
                current.Targets,
                evaluatedAtUtc);
        if (decision.Status != AnalysisConsentConfirmationStatus.Apply)
        {
            return MapConfirmation(decision, request.OperationId);
        }
        if (decision.ProposedHead is not AnalysisConsentSourceHead head
            || decision.ProposedReceipt
                is not AnalysisConsentOperationReceipt receipt)
        {
            return AnalysisConsentSourceCommitResult.Unknown(
                request.OperationId,
                MutationUnknown);
        }
        return await PersistAsync(
            context,
            head,
            receipt,
            priorHeadRow: current.HeadRow,
            insertHead: current.HeadRead.Status
                == AnalysisConsentReadStatus.KnownAbsent,
            mutation,
            cancellationToken);
    }

    private async ValueTask<AnalysisConsentSourceCommitResult>
        ConfirmCoreAsync(
            MediaDesktopDbContext context,
            AnalysisConsentConfirmationRequest request,
            AnalysisConsentOperationReadResult operationRead,
            MutationState mutation,
            CancellationToken cancellationToken)
    {
        if (operationRead.Status != AnalysisConsentReadStatus.KnownAbsent)
        {
            AnalysisConsentConfirmationDecision replay =
                AnalysisConsentSourceRules.Confirm(
                    request,
                    operationRead,
                    AnalysisGenerationCurrentReadResult.Unknown(
                        GenerationUnknown),
                    AnalysisConsentSourceHeadReadResult.Unknown(
                        HeadUnknown),
                    [],
                    default);
            return MapConfirmation(replay, request.OperationId);
        }

        AnalysisGenerationCurrentReadResult generationRead =
            await ReadGenerationAsync(
                context,
                request.Source.SpaceId,
                cancellationToken);
        HeadRead headRead =
            await ReadHeadAsync(
                context,
                request.Source,
                cancellationToken);
        AnalysisCurrentTargetsReadResult targetsRead =
            await AnalysisGrantCurrentTargetReader.ReadAsync(
                context,
                request.Source.SpaceId,
                request.Selections.Select(selection =>
                    selection.AssetId),
                cancellationToken);
        if (!targetsRead.IsReliable)
        {
            return AnalysisConsentSourceCommitResult.Unknown(
                request.OperationId,
                TargetUnknown);
        }
        if (targetsRead.Targets.Any(target =>
                target.PageOrderVersion is not null))
        {
            return AnalysisConsentSourceCommitResult.Rejected(
                request.OperationId,
                AnalysisConsentSourceCode.ConsumerUnsupported);
        }
        IReadOnlyList<AnalysisTargetIdentity> currentTargets =
            targetsRead.Targets;
        DateTimeOffset evaluatedAtUtc = _timeProvider.GetUtcNow();
        AnalysisConsentConfirmationDecision decision =
            AnalysisConsentSourceRules.Confirm(
                request,
                operationRead,
                generationRead,
                headRead.Result,
                currentTargets,
                evaluatedAtUtc);
        if (decision.Status
            != AnalysisConsentConfirmationStatus.Apply)
        {
            return MapConfirmation(decision, request.OperationId);
        }
        if (decision.ProposedHead is not AnalysisConsentSourceHead head
            || decision.ProposedReceipt is not
                AnalysisConsentOperationReceipt receipt)
        {
            return AnalysisConsentSourceCommitResult.Unknown(
                request.OperationId,
                MutationUnknown);
        }
        return await PersistAsync(
            context,
            head,
            receipt,
            headRead.PriorRow,
            insertHead: headRead.Result.Status
                == AnalysisConsentReadStatus.KnownAbsent,
            mutation,
            cancellationToken);
    }

    private async ValueTask<AnalysisConsentSourceCommitResult>
        WithdrawCoreAsync(
            MediaDesktopDbContext context,
            AnalysisConsentWithdrawalRequest request,
            AnalysisConsentOperationReadResult operationRead,
            MutationState mutation,
            CancellationToken cancellationToken)
    {
        if (operationRead.Status != AnalysisConsentReadStatus.KnownAbsent)
        {
            AnalysisConsentWithdrawalDecision replay =
                AnalysisConsentSourceRules.Withdraw(
                    request,
                    operationRead,
                    AnalysisConsentSourceHeadReadResult.Unknown(
                        HeadUnknown),
                    default);
            return MapWithdrawal(replay, request.OperationId);
        }

        HeadRead headRead =
            await ReadHeadAsync(
                context,
                request.Source,
                cancellationToken);
        DateTimeOffset evaluatedAtUtc = _timeProvider.GetUtcNow();
        AnalysisConsentWithdrawalDecision decision =
            AnalysisConsentSourceRules.Withdraw(
                request,
                operationRead,
                headRead.Result,
                evaluatedAtUtc);
        if (decision.Status != AnalysisConsentWithdrawalStatus.Apply)
        {
            return MapWithdrawal(decision, request.OperationId);
        }
        if (decision.ProposedHead is not AnalysisConsentSourceHead head
            || decision.ProposedReceipt is not
                AnalysisConsentOperationReceipt receipt
            || headRead.PriorRow is null)
        {
            return AnalysisConsentSourceCommitResult.Unknown(
                request.OperationId,
                MutationUnknown);
        }
        return await PersistAsync(
            context,
            head,
            receipt,
            headRead.PriorRow,
            insertHead: false,
            mutation,
            cancellationToken);
    }

    private static async ValueTask<
        AnalysisConsentSourceCommitResult> PersistAsync(
        MediaDesktopDbContext context,
        AnalysisConsentSourceHead head,
        AnalysisConsentOperationReceipt receipt,
        AnalysisConsentSourceHeadPersistenceRow? priorHeadRow,
        bool insertHead,
        MutationState mutation,
        CancellationToken cancellationToken)
    {
        AnalysisConsentSourceHeadPersistenceRow headRow =
            AnalysisConsentSourcePersistenceRowCodec.EncodeHead(head);
        AnalysisConsentSourceOperationPersistenceRow receiptRow =
            AnalysisConsentSourcePersistenceRowCodec.EncodeOperation(
                receipt);
        RequireCompatibleRows(headRow, receiptRow);
        _ = AnalysisConsentSourcePersistenceRowCodec.DecodeHead(headRow);
        _ = AnalysisConsentSourcePersistenceRowCodec.DecodeOperation(
            receiptRow);

        if (insertHead)
        {
            context.Set<AnalysisConsentSourceHeadPersistenceRow>()
                .Add(headRow);
        }
        else
        {
            if (priorHeadRow is null)
            {
                return AnalysisConsentSourceCommitResult.Unknown(
                    receipt.OperationId,
                    HeadUnknown);
            }
            mutation.WriteStarted = true;
            int updated = await context
                .Set<AnalysisConsentSourceHeadPersistenceRow>()
                .Where(row =>
                    row.SpaceId == head.Source.SpaceId
                    && row.SourceKind
                        == headRow.SourceKind
                    && row.SourceId == head.Source.SourceId
                    && row.AuthorizationRevision
                        == priorHeadRow.AuthorizationRevision
                    && row.State == priorHeadRow.State
                    && row.SourceRevision
                        == priorHeadRow.SourceRevision
                    && row.RestoreGeneration
                        == priorHeadRow.RestoreGeneration
                    && row.RevocationGeneration
                        == priorHeadRow.RevocationGeneration
                    && row.ApprovalOperationId
                        == priorHeadRow.ApprovalOperationId
                    && row.ApprovalGroupFingerprint
                        == priorHeadRow.ApprovalGroupFingerprint
                    && row.ApprovalGroupSchemaVersion
                        == priorHeadRow.ApprovalGroupSchemaVersion
                    && row.WithdrawalId == priorHeadRow.WithdrawalId
                    && row.ScopeEntries == priorHeadRow.ScopeEntries
                    && row.ScopeCapabilities
                        == priorHeadRow.ScopeCapabilities
                    && row.ScopeStartsAtUtc
                        == priorHeadRow.ScopeStartsAtUtc
                    && row.ScopeExpiresAtUtc
                        == priorHeadRow.ScopeExpiresAtUtc
                    && row.ChangedAtUtc == priorHeadRow.ChangedAtUtc
                    && row.RecordSha256
                        == priorHeadRow.RecordSha256)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(
                            row => row.AuthorizationRevision,
                            headRow.AuthorizationRevision)
                        .SetProperty(row => row.State, headRow.State)
                        .SetProperty(
                            row => row.SourceRevision,
                            headRow.SourceRevision)
                        .SetProperty(
                            row => row.RestoreGeneration,
                            headRow.RestoreGeneration)
                        .SetProperty(
                            row => row.RevocationGeneration,
                            headRow.RevocationGeneration)
                        .SetProperty(
                            row => row.ApprovalOperationId,
                            headRow.ApprovalOperationId)
                        .SetProperty(
                            row => row.ApprovalGroupFingerprint,
                            headRow.ApprovalGroupFingerprint)
                        .SetProperty(
                            row => row.ApprovalGroupSchemaVersion,
                            headRow.ApprovalGroupSchemaVersion)
                        .SetProperty(
                            row => row.WithdrawalId,
                            headRow.WithdrawalId)
                        .SetProperty(
                            row => row.ScopeEntries,
                            headRow.ScopeEntries)
                        .SetProperty(
                            row => row.ScopeCapabilities,
                            headRow.ScopeCapabilities)
                        .SetProperty(
                            row => row.ScopeStartsAtUtc,
                            headRow.ScopeStartsAtUtc)
                        .SetProperty(
                            row => row.ScopeExpiresAtUtc,
                            headRow.ScopeExpiresAtUtc)
                        .SetProperty(
                            row => row.ChangedAtUtc,
                            headRow.ChangedAtUtc)
                        .SetProperty(
                            row => row.RecordSha256,
                            headRow.RecordSha256),
                    cancellationToken);
            if (updated != 1)
            {
                return AnalysisConsentSourceCommitResult.Unknown(
                    receipt.OperationId,
                    HeadUnknown);
            }
        }

        context.Set<AnalysisConsentSourceOperationPersistenceRow>()
            .Add(receiptRow);
        mutation.WriteStarted = true;
        int changed = await context.SaveChangesAsync(cancellationToken);
        int expected = insertHead ? 2 : 1;
        return changed == expected
            ? AnalysisConsentSourceCommitResult.Committed(
                receipt.OperationId,
                receipt)
            : AnalysisConsentSourceCommitResult.Unknown(
                receipt.OperationId,
                MutationUnknown);
    }

    private static async ValueTask<AnalysisConsentOperationReadResult>
        ReadOperationAsync(
            MediaDesktopDbContext context,
            Guid expectedSpaceId,
            Guid operationId,
            CancellationToken cancellationToken)
    {
        Guid? ownerSpaceId =
            await context
                .Set<AnalysisConsentSourceOperationPersistenceRow>()
                .AsNoTracking()
                .Where(row => row.OperationId == operationId)
                .Select(row => (Guid?)row.SpaceId)
                .SingleOrDefaultAsync(cancellationToken);
        if (ownerSpaceId is not Guid owner)
        {
            return AnalysisConsentOperationReadResult.KnownAbsent();
        }
        if (owner != expectedSpaceId)
        {
            return AnalysisConsentOperationReadResult.Unknown(
                CrossSpace);
        }
        try
        {
            AnalysisConsentSourceOperationPersistenceRow? row =
                await context
                    .Set<AnalysisConsentSourceOperationPersistenceRow>()
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        value => value.OperationId == operationId
                            && value.SpaceId == expectedSpaceId,
                        cancellationToken);
            return row is null
                ? AnalysisConsentOperationReadResult.Unknown(
                    OperationUnknown)
                : AnalysisConsentOperationReadResult.Found(
                    AnalysisConsentSourcePersistenceRowCodec
                        .DecodeOperation(row));
        }
        catch (AnalysisPersistenceRowException)
        {
            return AnalysisConsentOperationReadResult.Unknown(
                OperationUnknown);
        }
    }

    private static async ValueTask<AnalysisGenerationCurrentReadResult>
        ReadGenerationAsync(
            MediaDesktopDbContext context,
            Guid spaceId,
            CancellationToken cancellationToken)
    {
        AnalysisSourceGenerationPersistenceRow? row =
            await context
                .Set<AnalysisSourceGenerationPersistenceRow>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    value => value.SpaceId == spaceId,
                    cancellationToken);
        if (row is null)
        {
            return AnalysisGenerationCurrentReadResult.KnownAbsent();
        }
        try
        {
            return AnalysisGenerationCurrentReadResult.Found(
                AnalysisGrantPersistenceRowCodec.DecodeGeneration(row)
                    .Generation);
        }
        catch (AnalysisPersistenceRowException)
        {
            return AnalysisGenerationCurrentReadResult.Unknown(
                GenerationUnknown);
        }
    }

    private static async ValueTask<HeadRead> ReadHeadAsync(
        MediaDesktopDbContext context,
        AnalysisConsentSourceKey source,
        CancellationToken cancellationToken)
    {
        AnalysisConsentSourceHeadPersistenceRow? row =
            await context
                .Set<AnalysisConsentSourceHeadPersistenceRow>()
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    value => value.SpaceId == source.SpaceId
                        && value.SourceKind
                            == SourceKind(source.Kind)
                        && value.SourceId == source.SourceId,
                    cancellationToken);
        if (row is null)
        {
            return new(
                AnalysisConsentSourceHeadReadResult.KnownAbsent(),
                PriorRow: null);
        }
        try
        {
            return new(
                AnalysisConsentSourceHeadReadResult.Found(
                    AnalysisConsentSourcePersistenceRowCodec
                        .DecodeHead(row)),
                row);
        }
        catch (AnalysisPersistenceRowException)
        {
            return new(
                AnalysisConsentSourceHeadReadResult.Unknown(HeadUnknown),
                PriorRow: null);
        }
    }

    private bool ValidSpaceUse(
        IAnalysisGrantPersistenceSpaceUse use)
    {
        SpaceContext context = use.Context;
        IRootClaimLease lease = use.ManagedLease;
        return context.SpaceId == _spaceId
            && use.DatabaseIdentity is not null
            && lease.Context.SpaceId == _spaceId
            && lease.Reference.SpaceId == _spaceId
            && lease.Context.DescriptorSha256
                == context.DescriptorSha256
            && lease.Reference.RootIdentity
                == context.DataRoot.Identity;
    }

    private static bool MatchesExpectedBinding(
        IAnalysisGrantPersistenceSpaceUse use,
        AnalysisConsentExpectedSpaceBinding expected) =>
        expected.SpaceId == use.Context.SpaceId.Value
        && expected.DatabaseIdentity == use.DatabaseIdentity
        && expected.DataRootIdentity == use.Context.DataRoot.Identity
        && string.Equals(
            expected.DescriptorSha256,
            use.Context.DescriptorSha256,
            StringComparison.Ordinal);

    private static bool ReviewedTargetsMatch(
        IReadOnlyList<AnalysisTargetIdentity> expected,
        IReadOnlyList<AnalysisTargetIdentity> current)
    {
        if (expected.Count != current.Count)
        {
            return false;
        }
        Dictionary<Guid, AnalysisTargetIdentity> byAsset =
            expected.ToDictionary(target => target.AssetId);
        return current.All(target =>
            byAsset.TryGetValue(
                target.AssetId,
                out AnalysisTargetIdentity? reviewed)
            && reviewed == target);
    }

    private static bool SupportedConfirmation(
        AnalysisConsentConfirmationRequest request) =>
        request.Source.Kind
            == AnalysisGrantSourceKind.ExplicitAssetSelection
        && request.Capabilities.Count == 1
        && request.Capabilities[0]
            == AnalysisCapability.MetadataRuleCandidates
        && request.Selections.All(selection =>
            selection.Locator is AnalysisWholeAssetLocator);

    private static AnalysisConsentSourceCommitResult MapConfirmation(
        AnalysisConsentConfirmationDecision decision,
        Guid operationId) =>
        decision.Status switch
        {
            AnalysisConsentConfirmationStatus.Apply =>
                throw new InvalidOperationException(
                    "Apply must be persisted separately."),
            AnalysisConsentConfirmationStatus.HistoricalReplay =>
                decision.HistoricalReceipt is
                    AnalysisConsentOperationReceipt historical
                && historical.OperationId == operationId
                    ? AnalysisConsentSourceCommitResult.HistoricalReplay(
                        operationId,
                        historical)
                    : AnalysisConsentSourceCommitResult.Unknown(
                        operationId,
                        OperationUnknown),
            AnalysisConsentConfirmationStatus.Unknown =>
                AnalysisConsentSourceCommitResult.Unknown(
                    operationId,
                    decision.ReasonCode
                        ?? AnalysisConsentSourceCode.Unknown),
            _ => AnalysisConsentSourceCommitResult.Rejected(
                operationId,
                decision.ReasonCode
                    ?? AnalysisConsentSourceCode.Unknown)
        };

    private static AnalysisConsentSourceCommitResult MapWithdrawal(
        AnalysisConsentWithdrawalDecision decision,
        Guid operationId) =>
        decision.Status switch
        {
            AnalysisConsentWithdrawalStatus.Apply =>
                throw new InvalidOperationException(
                    "Apply must be persisted separately."),
            AnalysisConsentWithdrawalStatus.HistoricalReplay =>
                decision.HistoricalReceipt is
                    AnalysisConsentOperationReceipt historical
                && historical.OperationId == operationId
                    ? AnalysisConsentSourceCommitResult.HistoricalReplay(
                        operationId,
                        historical)
                    : AnalysisConsentSourceCommitResult.Unknown(
                        operationId,
                        OperationUnknown),
            AnalysisConsentWithdrawalStatus.Unknown =>
                AnalysisConsentSourceCommitResult.Unknown(
                    operationId,
                    decision.ReasonCode
                        ?? AnalysisConsentSourceCode.Unknown),
            _ => AnalysisConsentSourceCommitResult.Rejected(
                operationId,
                decision.ReasonCode
                    ?? AnalysisConsentSourceCode.Unknown)
        };

    private static string SourceKind(AnalysisGrantSourceKind kind) =>
        kind.ToString().ToLowerInvariant();

    private static void RequireCompatibleRows(
        AnalysisConsentSourceHeadPersistenceRow head,
        AnalysisConsentSourceOperationPersistenceRow receipt)
    {
        bool sourceMatches =
            head.SpaceId == receipt.SpaceId
            && head.SourceKind == receipt.SourceKind
            && head.SourceId == receipt.SourceId;
        bool generationMatches =
            head.SourceRevision == receipt.SourceRevision
            && head.RestoreGeneration == receipt.RestoreGeneration
            && head.RevocationGeneration == receipt.RevocationGeneration;
        bool revisionsMatch =
            receipt.PriorAuthorizationRevision < long.MaxValue
            && receipt.PriorAuthorizationRevision + 1
                == receipt.ResultAuthorizationRevision
            && receipt.ResultAuthorizationRevision
                == head.AuthorizationRevision;
        bool groupsMatch =
            head.ApprovalGroupFingerprint
                == receipt.GroupFingerprint
            && head.ApprovalGroupSchemaVersion
                == receipt.GroupSchemaVersion;
        bool timesMatch = head.ChangedAtUtc == receipt.RecordedAtUtc;
        bool scopesMatch;
        if (receipt.OperationKind == "confirm")
        {
            scopesMatch =
                head.State == "active"
                && head.ApprovalOperationId == receipt.OperationId
                && head.WithdrawalId is null
                && receipt.WithdrawalId is null
                && head.ScopeEntries == receipt.ScopeEntries
                && head.ScopeCapabilities == receipt.ScopeCapabilities
                && head.ScopeStartsAtUtc == receipt.ScopeStartsAtUtc
                && head.ScopeExpiresAtUtc == receipt.ScopeExpiresAtUtc;
        }
        else if (receipt.OperationKind == "revoke")
        {
            scopesMatch =
                head.State == "revoked"
                && head.WithdrawalId == receipt.WithdrawalId
                && head.ScopeEntries is null
                && receipt.ScopeEntries is null
                && head.ScopeCapabilities is null
                && receipt.ScopeCapabilities is null
                && head.ScopeStartsAtUtc is null
                && receipt.ScopeStartsAtUtc is null
                && head.ScopeExpiresAtUtc is null
                && receipt.ScopeExpiresAtUtc is null;
        }
        else
        {
            scopesMatch = false;
        }

        if (!sourceMatches
            || !generationMatches
            || !revisionsMatch
            || !groupsMatch
            || !timesMatch
            || !scopesMatch)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Consent head and operation receipt do not describe the same "
                + "approved effect.");
        }
    }

    private static async ValueTask TryDisposeAsync(
        IAsyncDisposable? disposable,
        AnalysisConsentSourceCleanupStage stage,
        ICollection<AnalysisConsentSourceCleanupFailure> failures)
    {
        if (disposable is null)
        {
            return;
        }
        try
        {
            await disposable.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failures.Add(
                new AnalysisConsentSourceCleanupFailure(
                    stage,
                    exception));
        }
    }

    private sealed class MutationState
    {
        public bool WriteStarted { get; set; }

        public bool CommitStarted { get; set; }
    }

    private sealed record HeadRead(
        AnalysisConsentSourceHeadReadResult Result,
        AnalysisConsentSourceHeadPersistenceRow? PriorRow);
}
