using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;
using TraceFold.Media.Infrastructure.Persistence;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed record AnalysisGrantTransactionValidation(
    AnalysisGrantValidationResult Result,
    DateTimeOffset? ScopeExpiresAtUtc);

/// <summary>
/// Caller-transaction validation core. It borrows resources but never acquires,
/// opens, commits or disposes a space/context/connection/transaction.
/// </summary>
internal static class AnalysisGrantTransactionValidator
{
    private const string SpaceMismatch =
        "analysis.grant.validation_space_mismatch";
    private const string RequestInvalid =
        "analysis.grant.validation_request_invalid";
    private const string ClockInvalid =
        "analysis.grant.validation_clock_invalid";
    private const string CurrentSourceMissing =
        "analysis.grant.current_source_missing";
    private const string RestoreChanged =
        "analysis.grant.restore_generation_changed";
    private const string ValidationUnknown =
        "analysis.grant.validation_unknown";
    private const string TargetMismatch =
        "analysis.grant.scope_mismatch";
    private const string TargetReadUnknown =
        "analysis.grant.target_unknown";

    /// <summary>
    /// Validates request shape, the trusted UTC clock and the assigned space
    /// before any resource is opened. A null result means request preflight
    /// succeeded.
    /// </summary>
    internal static AnalysisGrantValidationResult? ValidateRequest(
        AnalysisGrantValidationRequest request,
        SpaceId expectedSpaceId,
        DateTimeOffset evaluatedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsTrustedUtc(evaluatedAtUtc))
        {
            return Unknown(
                ClockInvalid,
                null,
                null,
                evaluatedAtUtc);
        }
        if (request.GrantId == Guid.Empty
            || request.Target is null
            || request.Locator is null)
        {
            return Unknown(
                RequestInvalid,
                null,
                null,
                evaluatedAtUtc);
        }
        if (request.Target.SpaceId != expectedSpaceId.Value)
        {
            return Unknown(
                SpaceMismatch,
                null,
                null,
                evaluatedAtUtc);
        }
        return null;
    }

    /// <summary>
    /// Reads and validates grant, generation, consent head/receipt, current
    /// target and page-order facts through the caller's enlisted transaction.
    /// The returned scope expiry is used only by the caller's post-release
    /// trusted-clock check.
    /// </summary>
    internal static async ValueTask<AnalysisGrantTransactionValidation>
        ValidateAsync(
            MediaDesktopDbContext context,
            IDbContextTransaction enlistedTransaction,
            SpaceId spaceId,
            AnalysisGrantValidationRequest request,
            DateTimeOffset evaluatedAtUtc,
            AnalysisGrantExecutionCapture capture,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(enlistedTransaction);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(capture);
        if (context.Database.CurrentTransaction is not
                IDbContextTransaction currentTransaction
            || !ReferenceEquals(
                currentTransaction.GetDbTransaction(),
                enlistedTransaction.GetDbTransaction()))
        {
            throw new InvalidOperationException(
                "Grant transaction validation requires the caller's "
                + "enlisted context transaction.");
        }

        AnalysisGrantValidationResult? result = null;
        DateTimeOffset? scopeExpiresAtUtc = null;
        AnalysisGrantPersistenceRow? grantRow = await context
            .Set<AnalysisGrantPersistenceRow>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                row => row.SpaceId == spaceId.Value
                    && row.GrantId == request.GrantId,
                cancellationToken);
        AnalysisSourceGenerationPersistenceRow? generationRow = await context
            .Set<AnalysisSourceGenerationPersistenceRow>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                row => row.SpaceId == spaceId.Value,
                cancellationToken);
        if (generationRow is null)
        {
            result = Unknown(
                CurrentSourceMissing,
                null,
                null,
                evaluatedAtUtc);
        }
        else
        {
            AnalysisGrantSourceGeneration generation =
                AnalysisGrantPersistenceRowCodec
                    .DecodeGeneration(generationRow)
                    .Generation;
            if (generation.SpaceId != spaceId.Value)
            {
                result = Unknown(
                    SpaceMismatch,
                    null,
                    null,
                    evaluatedAtUtc);
            }
            else if (grantRow is null)
            {
                result = AnalysisGrantValidationRules.Evaluate(
                    storedGrant: null,
                    TrustedRequest(request, evaluatedAtUtc),
                    CurrentSource(generation));
            }
            else
            {
                AnalysisGrantPersistenceRecord record =
                    AnalysisGrantPersistenceRowCodec.Decode(grantRow);
                if (record.SourceGeneration.SpaceId != spaceId.Value
                    || record.Grant.Target.SpaceId != spaceId.Value)
                {
                    result = Unknown(
                        SpaceMismatch,
                        null,
                        null,
                        evaluatedAtUtc);
                }
                else if (record.SourceGeneration.RestoreGeneration
                    != generation.RestoreGeneration)
                {
                    result = new(
                        AnalysisGrantValidationStatus.SourceChanged,
                        ValidatedGrant: null,
                        generation.SourceRevision,
                        generation.RevocationGeneration,
                        evaluatedAtUtc,
                        RestoreChanged);
                }
                else if (record.RevokedAtUtc is not null
                    || record.RevocationId is not null)
                {
                    result = new(
                        AnalysisGrantValidationStatus.Revoked,
                        ValidatedGrant: null,
                        generation.SourceRevision,
                        generation.RevocationGeneration,
                        evaluatedAtUtc,
                        "analysis.grant.revoked");
                }
                else
                {
                    AnalysisGrant grant = record.Grant;
                    AnalysisGrantValidationResult validation =
                        AnalysisGrantValidationRules.Evaluate(
                            grant,
                            TrustedRequest(request, evaluatedAtUtc),
                            CurrentSource(generation));
                    if (validation.Status
                        != AnalysisGrantValidationStatus.Valid)
                    {
                        result = validation;
                    }
                    else
                    {
                        AnalysisCurrentTargetsReadResult currentTargetsRead =
                            await AnalysisGrantCurrentTargetReader.ReadAsync(
                                context,
                                spaceId.Value,
                                [request.Target.AssetId],
                                cancellationToken);
                        if (!currentTargetsRead.IsReliable)
                        {
                            result = Unknown(
                                TargetReadUnknown,
                                generation.SourceRevision,
                                generation.RevocationGeneration,
                                evaluatedAtUtc);
                        }
                        else
                        {
                            AnalysisTargetIdentity? currentTarget =
                                currentTargetsRead.Targets.FirstOrDefault(
                                    target => target.AssetId
                                        == request.Target.AssetId);
                            if (currentTarget is null
                                || currentTarget != request.Target
                                || currentTarget != grant.Target)
                            {
                                result = new(
                                    AnalysisGrantValidationStatus.ScopeMismatch,
                                    ValidatedGrant: null,
                                    generation.SourceRevision,
                                    generation.RevocationGeneration,
                                    evaluatedAtUtc,
                                    TargetMismatch);
                            }
                            else
                            {
                                AnalysisConsentSourceKey source =
                                    AnalysisConsentSourceKey.Create(
                                        spaceId.Value,
                                        grant.Source.Kind,
                                        grant.Source.SourceId);
                                AnalysisConsentApprovalReadResult approval =
                                    await AnalysisConsentApprovalReader
                                        .ReadAsync(
                                            context,
                                            source,
                                            cancellationToken);
                                if (approval.HeadRead.Status
                                    == AnalysisConsentReadStatus.Unknown)
                                {
                                    string approvalReason =
                                        approval.HeadRead.ReasonCode
                                        ?? ValidationUnknown;
                                    capture.ObservePrimary(
                                        approvalReason,
                                        approval.PrimaryCause);
                                    result = Unknown(
                                        approvalReason,
                                        generation.SourceRevision,
                                        generation.RevocationGeneration,
                                        evaluatedAtUtc);
                                }
                                else if (approval.HeadRead.Status
                                        != AnalysisConsentReadStatus.Found
                                    || approval.HeadRead.Head is not
                                        AnalysisConsentSourceHead head)
                                {
                                    result = new(
                                        AnalysisGrantValidationStatus
                                            .ScopeMismatch,
                                        ValidatedGrant: null,
                                        generation.SourceRevision,
                                        generation.RevocationGeneration,
                                        evaluatedAtUtc,
                                        AnalysisConsentSourceCode
                                            .GrantNotApproved);
                                }
                                else if (head.State
                                    == AnalysisConsentHeadState.Revoked)
                                {
                                    result = new(
                                        AnalysisGrantValidationStatus.Revoked,
                                        ValidatedGrant: null,
                                        generation.SourceRevision,
                                        generation.RevocationGeneration,
                                        evaluatedAtUtc,
                                        "analysis.grant.revoked");
                                }
                                else if (approval.ReceiptRead.Status
                                    == AnalysisConsentReadStatus.Unknown)
                                {
                                    string approvalReason =
                                        approval.ReceiptRead.ReasonCode
                                        ?? ValidationUnknown;
                                    capture.ObservePrimary(
                                        approvalReason,
                                        approval.PrimaryCause);
                                    result = Unknown(
                                        approvalReason,
                                        generation.SourceRevision,
                                        generation.RevocationGeneration,
                                        evaluatedAtUtc);
                                }
                                else if (approval.ReceiptRead.Status
                                        != AnalysisConsentReadStatus.Found
                                    || approval.ReceiptRead.Receipt is not
                                        AnalysisConsentOperationReceipt receipt)
                                {
                                    result = Unknown(
                                        AnalysisConsentSourceCode
                                            .ApprovalReceiptMismatch,
                                        generation.SourceRevision,
                                        generation.RevocationGeneration,
                                        evaluatedAtUtc);
                                }
                                else
                                {
                                    AnalysisGrantValidationResult?
                                        capabilityFailure = null;
                                    foreach (AnalysisCapability capability
                                             in grant.Capabilities)
                                    {
                                        AnalysisConsentGrantBindingResult
                                            binding =
                                                AnalysisConsentSourceRules
                                                    .BindGrant(
                                                        source,
                                                        approval.HeadRead,
                                                        approval.ReceiptRead,
                                                        generation,
                                                        currentTarget,
                                                        request.Locator,
                                                        capability,
                                                        evaluatedAtUtc);
                                        if (binding.Status
                                            != AnalysisConsentGrantBindingStatus
                                                .Eligible)
                                        {
                                            if (binding.Status
                                                == AnalysisConsentGrantBindingStatus
                                                    .Unknown)
                                            {
                                                capture.ObservePrimary(
                                                    binding.ReasonCode
                                                        ?? ValidationUnknown,
                                                    approval.PrimaryCause);
                                            }
                                            capabilityFailure = BindingFailure(
                                                binding,
                                                head,
                                                generation,
                                                evaluatedAtUtc);
                                            break;
                                        }
                                        if (binding.Binding is not
                                                AnalysisConsentGrantBinding
                                                    eligible
                                            || !AnalysisConsentGrantWindow
                                                .MatchesBinding(
                                                    grant,
                                                    eligible))
                                        {
                                            capabilityFailure = new(
                                                AnalysisGrantValidationStatus
                                                    .ScopeMismatch,
                                                ValidatedGrant: null,
                                                generation.SourceRevision,
                                                generation.RevocationGeneration,
                                                evaluatedAtUtc,
                                                TargetMismatch);
                                            break;
                                        }
                                    }
                                    if (capabilityFailure is not null)
                                    {
                                        result = capabilityFailure;
                                    }
                                    else if (!AnalysisConsentGrantWindow
                                        .Matches(
                                            grant,
                                            head,
                                            receipt,
                                            evaluatedAtUtc))
                                    {
                                        result = new(
                                            AnalysisGrantValidationStatus
                                                .ScopeMismatch,
                                            ValidatedGrant: null,
                                            generation.SourceRevision,
                                            generation.RevocationGeneration,
                                            evaluatedAtUtc,
                                            AnalysisConsentSourceCode
                                                .TimeInactive);
                                    }
                                    else
                                    {
                                        scopeExpiresAtUtc =
                                            head.ApprovedScope!.TimePolicy
                                                .ExpiresAtUtc;
                                        result = validation;
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        return new(
            result ?? Unknown(
                ValidationUnknown,
                null,
                null,
                evaluatedAtUtc),
            scopeExpiresAtUtc);
    }

    /// <summary>
    /// Applies the post-release trusted-clock non-regression and expiry checks.
    /// The caller must obtain <paramref name="finalEvaluatedAtUtc"/> only after
    /// its owned resources have closed.
    /// </summary>
    internal static AnalysisGrantValidationResult FinalizePostTime(
        AnalysisGrantValidationResult result,
        DateTimeOffset? scopeExpiresAtUtc,
        DateTimeOffset evaluatedAtUtc,
        DateTimeOffset finalEvaluatedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!IsTrustedUtc(finalEvaluatedAtUtc)
            || finalEvaluatedAtUtc < evaluatedAtUtc)
        {
            return Unknown(
                ClockInvalid,
                result.CurrentSourceRevision,
                result.CurrentRevocationGeneration,
                evaluatedAtUtc);
        }
        if (result is
            {
                Status: AnalysisGrantValidationStatus.Valid,
                ValidatedGrant: AnalysisGrant validatedGrant
            } validResult)
        {
            if (finalEvaluatedAtUtc >= validatedGrant.ExpiresAtUtc
                || scopeExpiresAtUtc is not DateTimeOffset scopeExpiry
                || finalEvaluatedAtUtc >= scopeExpiry)
            {
                return new(
                    AnalysisGrantValidationStatus.Expired,
                    ValidatedGrant: null,
                    validResult.CurrentSourceRevision,
                    validResult.CurrentRevocationGeneration,
                    evaluatedAtUtc,
                    "analysis.grant.expired");
            }
        }
        return result;
    }

    private static AnalysisGrantValidationResult BindingFailure(
        AnalysisConsentGrantBindingResult binding,
        AnalysisConsentSourceHead head,
        AnalysisGrantSourceGeneration generation,
        DateTimeOffset evaluatedAtUtc)
    {
        AnalysisGrantValidationStatus status = binding.Status switch
        {
            AnalysisConsentGrantBindingStatus.NotApproved
                when head.State == AnalysisConsentHeadState.Revoked =>
                AnalysisGrantValidationStatus.Revoked,
            AnalysisConsentGrantBindingStatus.ApprovalGenerationMismatch =>
                AnalysisGrantValidationStatus.SourceChanged,
            AnalysisConsentGrantBindingStatus.Unknown =>
                AnalysisGrantValidationStatus.Unknown,
            _ => AnalysisGrantValidationStatus.ScopeMismatch
        };
        return new(
            status,
            ValidatedGrant: null,
            generation.SourceRevision,
            generation.RevocationGeneration,
            evaluatedAtUtc,
            status == AnalysisGrantValidationStatus.Revoked
                ? "analysis.grant.revoked"
                : binding.ReasonCode ?? TargetMismatch);
    }

    private static AnalysisGrantValidationRequest TrustedRequest(
        AnalysisGrantValidationRequest request,
        DateTimeOffset evaluatedAtUtc) =>
        new(
            request.GrantId,
            request.Target,
            request.Locator,
            request.Capability,
            evaluatedAtUtc);

    private static AnalysisGrantCurrentSource CurrentSource(
        AnalysisGrantSourceGeneration generation) =>
        new(
            generation.SourceRevision,
            generation.RevocationGeneration);

    private static bool IsTrustedUtc(DateTimeOffset value) =>
        value != default && value.Offset == TimeSpan.Zero;

    private static AnalysisGrantValidationResult Unknown(
        string reasonCode,
        long? currentSourceRevision,
        long? currentRevocationGeneration,
        DateTimeOffset evaluatedAtUtc) =>
        new(
            AnalysisGrantValidationStatus.Unknown,
            ValidatedGrant: null,
            currentSourceRevision,
            currentRevocationGeneration,
            evaluatedAtUtc,
            reasonCode);
}
