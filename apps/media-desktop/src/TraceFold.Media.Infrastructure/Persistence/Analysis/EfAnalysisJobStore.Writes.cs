using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed partial class EfAnalysisJobStore
{
    private const string RequestConflict =
        "analysis.persistence.request_conflict";
    private const string BindingConflict =
        "analysis.persistence.binding_conflict";
    private const string DuplicateConflict =
        "analysis.persistence.duplicate_conflict";
    private const string RevisionConflict =
        "analysis.persistence.revision_conflict";
    private const string ClaimMismatch =
        "analysis.persistence.claim_mismatch";
    private const string LeaseExpired =
        "analysis.persistence.lease_expired";
    private const string InvalidTransition =
        "analysis.persistence.invalid_transition";
    private const string RetryTargetInvalid =
        "analysis.job.retry_target_invalid";
    private const string NoEligibleQueuedJob =
        "analysis.job.no_eligible_queued_job";
    private const string ClaimTransitionTimeInvalid =
        "analysis.job.claim_transition_time_invalid";
    private const string TransitionTimeInvalid =
        "analysis.job.transition_time_invalid";
    private const string ControlAuthorityExpired =
        "analysis.job.control_authority_expired";
    private const string ControlAuthorityInvalid =
        "analysis.job.control_authority_invalid";
    private const string GrantExpired =
        "analysis.grant.expired";

    public async Task<AnalysisJobRequestResult> AcceptRequestAsync(
        AnalysisAuthorizedJobRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Request.Intent.SpaceId != _spaceId.Value
            || request.Authorization.Target.SpaceId != _spaceId.Value
            || request.ExpectedSourceGeneration.SpaceId != _spaceId.Value)
        {
            return RequestResult(
                AnalysisJobRequestStatus.BindingConflict,
                BindingConflict);
        }

        string operationFingerprint =
            ComputeRequestOperationFingerprint(request);
        return await ExecuteWriteAsync(
            nameof(AcceptRequestAsync),
            request.Request.RequestId,
            AnalysisJobOperationFamily.Request,
            false,
            operationFingerprint,
            acknowledgement => ReplayRequest(
                acknowledgement,
                request,
                operationFingerprint),
            reason => RequestResult(
                AnalysisJobRequestStatus.Unknown,
                reason),
            reason => RequestResult(
                AnalysisJobRequestStatus.Unauthorized,
                reason),
            result => result.ReasonCode,
            (spaceUse, context, transaction, capture, token) =>
                AcceptRequestCoreAsync(
                    context,
                    transaction,
                    request,
                    capture,
                    token),
            cancellationToken);
    }

    public async Task<AnalysisClaimNextResult> ClaimNextAsync(
        AnalysisClaimNextRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SpaceId != _spaceId.Value)
        {
            return ClaimResult(
                AnalysisClaimNextStatus.Unauthorized,
                SpaceMismatch);
        }

        return await ExecuteWriteAsync(
            nameof(ClaimNextAsync),
            request.ClaimTransitionId,
            AnalysisJobOperationFamily.Claim,
            false,
            request.PayloadFingerprint,
            acknowledgement => ReplayClaim(
                acknowledgement,
                request),
            reason => ClaimResult(
                AnalysisClaimNextStatus.Unknown,
                reason),
            reason => ClaimResult(
                AnalysisClaimNextStatus.Unauthorized,
                reason),
            result => result.ReasonCode,
            (spaceUse, context, transaction, capture, token) =>
                ClaimNextCoreAsync(
                    context,
                    transaction,
                    request,
                    capture,
                    token),
            cancellationToken);
    }

    public async Task<AnalysisLeaseRenewalResult> RenewClaimAsync(
        AnalysisLeaseRenewalRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Authorization.Target.SpaceId != _spaceId.Value
            || request.ExpectedSourceGeneration.SpaceId != _spaceId.Value)
        {
            return RenewResult(
                AnalysisLeaseRenewalStatus.Unauthorized,
                SpaceMismatch);
        }

        return await ExecuteWriteAsync(
            nameof(RenewClaimAsync),
            request.TransitionId,
            AnalysisJobOperationFamily.RenewClaim,
            false,
            request.PayloadFingerprint,
            acknowledgement => ReplayRenew(
                acknowledgement,
                request),
            reason => RenewResult(
                AnalysisLeaseRenewalStatus.Unknown,
                reason),
            reason => RenewResult(
                AnalysisLeaseRenewalStatus.Unauthorized,
                reason),
            result => result.ReasonCode,
            (spaceUse, context, transaction, capture, token) =>
                RenewClaimCoreAsync(
                    context,
                    transaction,
                    request,
                    capture,
                    token),
            cancellationToken);
    }

    public async Task<AnalysisJobTransitionResult> StartAsync(
        AnalysisStartRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Transition.JobId == Guid.Empty
            || request.Authorization.Target.SpaceId != _spaceId.Value
            || request.ExpectedSourceGeneration.SpaceId != _spaceId.Value)
        {
            return TransitionResult(
                AnalysisJobTransitionStatus.Unauthorized,
                SpaceMismatch);
        }

        return await ExecuteWriteAsync(
            nameof(StartAsync),
            request.Transition.TransitionId,
            AnalysisJobOperationFamily.Transition,
            false,
            request.PayloadFingerprint,
            acknowledgement => ReplayTransition(
                acknowledgement,
                request.PayloadFingerprint),
            reason => TransitionResult(
                AnalysisJobTransitionStatus.Unknown,
                reason),
            reason => TransitionResult(
                AnalysisJobTransitionStatus.Unauthorized,
                reason),
            result => result.ReasonCode,
            (spaceUse, context, transaction, capture, token) =>
                StartCoreAsync(
                    context,
                    transaction,
                    request,
                    capture,
                    token),
            cancellationToken);
    }

    public async Task<AnalysisJobTransitionResult>
        ResumeInterruptedAsync(
            AnalysisResumeRequest request,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Transition.JobId == Guid.Empty
            || request.Authorization.Target.SpaceId != _spaceId.Value
            || request.ExpectedSourceGeneration.SpaceId != _spaceId.Value)
        {
            return TransitionResult(
                AnalysisJobTransitionStatus.Unauthorized,
                SpaceMismatch);
        }

        return await ExecuteWriteAsync(
            nameof(ResumeInterruptedAsync),
            request.Transition.TransitionId,
            AnalysisJobOperationFamily.Transition,
            false,
            request.PayloadFingerprint,
            acknowledgement => ReplayTransition(
                acknowledgement,
                request.PayloadFingerprint),
            reason => TransitionResult(
                AnalysisJobTransitionStatus.Unknown,
                reason),
            reason => TransitionResult(
                AnalysisJobTransitionStatus.Unauthorized,
                reason),
            result => result.ReasonCode,
            (spaceUse, context, transaction, capture, token) =>
                ResumeCoreAsync(
                    context,
                    transaction,
                    request,
                    capture,
                    token),
            cancellationToken);
    }

    public async Task<AnalysisJobTransitionResult>
        ApplyControlTransitionAsync(
            AnalysisJobControlRequest request,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Authority.SpaceId != _spaceId.Value
            || request.Transition.JobId == Guid.Empty)
        {
            return TransitionResult(
                AnalysisJobTransitionStatus.Unauthorized,
                SpaceMismatch);
        }

        return await ExecuteWriteAsync(
            nameof(ApplyControlTransitionAsync),
            request.Transition.TransitionId,
            AnalysisJobOperationFamily.Transition,
            true,
            request.PayloadFingerprint,
            acknowledgement => ReplayTransition(
                acknowledgement,
                request.PayloadFingerprint),
            reason => TransitionResult(
                AnalysisJobTransitionStatus.Unknown,
                reason),
            reason => TransitionResult(
                AnalysisJobTransitionStatus.Unauthorized,
                reason),
            result => result.ReasonCode,
            (spaceUse, context, transaction, capture, token) =>
                ControlCoreAsync(
                    spaceUse,
                    context,
                    transaction,
                    request,
                    capture,
                    token),
            cancellationToken);
    }

    private async Task<JobMutation<AnalysisJobRequestResult>>
        AcceptRequestCoreAsync(
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisAuthorizedJobRequest request,
            AnalysisGrantExecutionCapture capture,
            CancellationToken cancellationToken)
    {
        DateTimeOffset? trustedNow = GetTrustedNow();
        if (trustedNow is not DateTimeOffset now)
        {
            return RequestMutation(
                AnalysisJobRequestStatus.Unknown,
                ClockInvalid,
                acknowledgement: null);
        }
        if (request.Request.RequestedAtUtc == default
            || request.Request.RequestedAtUtc > now)
        {
            return RequestMutation(
                AnalysisJobRequestStatus.Conflict,
                InvalidRequest,
                acknowledgement: new(
                    nameof(AnalysisJobRequestStatus.Conflict),
                    Snapshot: null,
                    InvalidRequest,
                    now));
        }

        JobAuthorizationCheck authorization =
            await ValidateAuthorizationAsync(
                context,
                transaction,
                request.Authorization,
                request.ExpectedSourceGeneration,
                capture,
                cancellationToken);
        if (!authorization.IsValid)
        {
            bool rejected =
                authorization.Status
                    != AnalysisGrantValidationStatus.Unknown;
            return RequestMutation(
                rejected
                    ? AnalysisJobRequestStatus.Unauthorized
                    : AnalysisJobRequestStatus.Unknown,
                authorization.ReasonCode ?? AuthorizationRejected,
                rejected
                    ? new JobAcknowledgementWrite(
                        nameof(AnalysisJobRequestStatus.Unauthorized),
                        Snapshot: null,
                        authorization.ReasonCode ?? AuthorizationRejected,
                        now)
                    : null);
        }

        if (request.Request.RetryOfJobId is Guid retryOfJobId)
        {
            StoredJobReadResult retryTarget =
                await ReadStoredJobAsync(
                    context,
                    retryOfJobId,
                    trackChanges: false,
                    cancellationToken);
            if (retryTarget.Status == StoredJobReadStatus.Unknown
                || retryTarget.Job is not StoredJob retry
                || retry.Snapshot.Job.State
                    is not (
                        AnalysisJobState.Cancelled
                        or AnalysisJobState.Failed
                        or AnalysisJobState.Stale))
            {
                bool unknown =
                    retryTarget.Status == StoredJobReadStatus.Unknown;
                return RequestMutation(
                    unknown
                        ? AnalysisJobRequestStatus.Unknown
                        : AnalysisJobRequestStatus.Conflict,
                    unknown
                        ? retryTarget.ReasonCode ?? ReadUnknown
                        : RetryTargetInvalid,
                    unknown
                        ? null
                        : new JobAcknowledgementWrite(
                            nameof(AnalysisJobRequestStatus.Conflict),
                            Snapshot: null,
                            RetryTargetInvalid,
                            now));
            }
        }

        AnalysisJobPersistenceRow? existingRequest = await context
            .AnalysisJobs
            .AsNoTracking()
            .SingleOrDefaultAsync(
                row => row.RequestId == request.Request.RequestId,
                cancellationToken);
        if (existingRequest is not null)
        {
            return RequestMutation(
                AnalysisJobRequestStatus.Unknown,
                "analysis.job.request_job_without_ack",
                acknowledgement: null);
        }

        AnalysisJobSnapshot? coalesced = null;
        if (request.Request.Mode == AnalysisRequestMode.CoalesceActive)
        {
            // Exclude terminal history before ORDER BY/LIMIT so older terminal
            // rows cannot consume the bounded candidate window.
            IQueryable<AnalysisJobPersistenceRow> query = context
                .AnalysisJobs
                .FromSqlInterpolated($"""
                    SELECT *
                    FROM "analysis_jobs"
                    WHERE "intent_space_id" = {_spaceId.Value}
                      AND "authorization_space_id" = {_spaceId.Value}
                      AND "job_state" IN
                          ('queued', 'claimed', 'running', 'cancelling')
                      AND "authorized_effect_fingerprint" =
                          {request.EffectFingerprint}
                    ORDER BY "requested_at_utc", "job_id"
                    LIMIT {MaximumCoalescingCandidates}
                    """);
            AnalysisJobPersistenceRow[] candidates =
                await query.AsNoTracking().ToArrayAsync(cancellationToken);
            foreach (AnalysisJobPersistenceRow candidate in candidates)
            {
                AnalysisJobSnapshot candidateSnapshot =
                    AnalysisJobPersistenceRowCodec.Decode(candidate);
                if (IsCoalescibleState(candidateSnapshot.Job.State))
                {
                    coalesced = candidateSnapshot;
                    break;
                }
            }
        }

        DateTimeOffset? finalClock = GetTrustedNow();
        if (finalClock is not DateTimeOffset finalNow
            || finalNow < now
            || finalNow < authorization.EvaluatedAtUtc)
        {
            return RequestMutation(
                AnalysisJobRequestStatus.Unknown,
                ClockInvalid,
                acknowledgement: null);
        }
        if (!AuthorizationWindowCurrent(authorization, finalNow))
        {
            return RequestMutation(
                AnalysisJobRequestStatus.Unauthorized,
                GrantExpired,
                new JobAcknowledgementWrite(
                    nameof(AnalysisJobRequestStatus.Unauthorized),
                    Snapshot: null,
                    GrantExpired,
                    finalNow));
        }
        if (coalesced is not null)
        {
            return new(
                new AnalysisJobRequestResult(
                    AnalysisJobRequestStatus.Coalesced,
                    coalesced,
                    ReasonCode: null),
                new JobAcknowledgementWrite(
                    nameof(AnalysisJobRequestStatus.Coalesced),
                    coalesced,
                    ReasonCode: null,
                    finalNow));
        }

        Guid jobId = Guid.NewGuid();
        if (jobId == Guid.Empty)
        {
            return RequestMutation(
                AnalysisJobRequestStatus.Unknown,
                "analysis.job.id_generation_failed",
                acknowledgement: null);
        }
        AnalysisJob queued = AnalysisJob.CreateQueued(
            jobId,
            request.Request.Intent,
            finalNow);
        var binding = new AnalysisAuthorizationBinding(
            request.Authorization.GrantId,
            request.Authorization.Target,
            request.ExpectedSourceGeneration);
        var snapshot = new AnalysisJobSnapshot(
            request.Request,
            queued,
            binding,
            request.EffectFingerprint);
        AnalysisJobPersistenceRow row =
            AnalysisJobPersistenceRowCodec.Encode(snapshot);
        context.AnalysisJobs.Add(row);
        return new(
            new AnalysisJobRequestResult(
                AnalysisJobRequestStatus.Created,
                snapshot,
                ReasonCode: null),
            new JobAcknowledgementWrite(
                nameof(AnalysisJobRequestStatus.Created),
                snapshot,
                ReasonCode: null,
                finalNow));
    }

    private async Task<JobMutation<AnalysisClaimNextResult>>
        ClaimNextCoreAsync(
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisClaimNextRequest request,
            AnalysisGrantExecutionCapture capture,
            CancellationToken cancellationToken)
    {
        DateTimeOffset? trustedNow = GetTrustedNow();
        if (trustedNow is not DateTimeOffset now)
        {
            return ClaimMutation(
                AnalysisClaimNextStatus.Unknown,
                ClockInvalid,
                acknowledgement: null);
        }
        if (request.ClaimedAtUtc == default
            || request.ClaimedAtUtc > now
            || request.ExpiresAtUtc <= now)
        {
            return ClaimMutation(
                AnalysisClaimNextStatus.LeaseConflict,
                ClaimTransitionTimeInvalid,
                acknowledgement: new(
                    nameof(AnalysisClaimNextStatus.LeaseConflict),
                    Snapshot: null,
                    ClaimTransitionTimeInvalid,
                    now));
        }

        JobAuthorizationCheck authorization =
            await ValidateAuthorizationAsync(
                context,
                transaction,
                request.Authorization,
                request.ExpectedSourceGeneration,
                capture,
                cancellationToken);
        if (!authorization.IsValid)
        {
            bool rejected =
                authorization.Status
                    != AnalysisGrantValidationStatus.Unknown;
            return ClaimMutation(
                rejected
                    ? AnalysisClaimNextStatus.Unauthorized
                    : AnalysisClaimNextStatus.Unknown,
                authorization.ReasonCode ?? AuthorizationRejected,
                rejected
                    ? new JobAcknowledgementWrite(
                        nameof(AnalysisClaimNextStatus.Unauthorized),
                        Snapshot: null,
                        authorization.ReasonCode ?? AuthorizationRejected,
                        now)
                    : null);
        }

        LocatorColumns locator =
            AnalysisPersistenceRowCodec.EncodeLocator(
                request.Authorization.Locator);
        string capability =
            request.Authorization.Capability.ToString().ToLowerInvariant();
        string locatorKind = locator.Kind.ToString().ToLowerInvariant();
        // Keep the exact queue predicate and stable time+identity ordering in
        // SQLite before selecting the single CAS candidate.
        IQueryable<AnalysisJobPersistenceRow> queue = context
            .AnalysisJobs
            .FromSqlInterpolated($"""
                SELECT *
                FROM "analysis_jobs"
                WHERE "intent_space_id" = {_spaceId.Value}
                  AND "authorization_space_id" = {_spaceId.Value}
                  AND "job_state" = 'queued'
                  AND "intent_asset_id" =
                      {request.Authorization.Target.AssetId}
                  AND "authorization_grant_id" =
                      {request.Authorization.GrantId}
                  AND "authorization_asset_id" =
                      {request.Authorization.Target.AssetId}
                  AND "authorization_source_sha256" =
                      {request.Authorization.Target.SourceSha256}
                  AND "authorization_metadata_version" =
                      {request.Authorization.Target.MetadataVersion}
                  AND "authorization_page_order_version" IS
                      {request.Authorization.Target.PageOrderVersion}
                  AND "authorization_lifecycle_version" =
                      {request.Authorization.Target.LifecycleVersion}
                  AND "authorization_source_revision" =
                      {request.ExpectedSourceGeneration.SourceRevision}
                  AND "authorization_restore_generation" =
                      {request.ExpectedSourceGeneration.RestoreGeneration}
                  AND "authorization_revocation_generation" =
                      {request.ExpectedSourceGeneration
                          .RevocationGeneration}
                  AND "capability" = {capability}
                  AND "intent_locator_kind" = {locatorKind}
                  AND "intent_locator_data" = {locator.Data}
                ORDER BY "requested_at_utc", "job_id"
                LIMIT 1
                """);
        AnalysisJobPersistenceRow? candidate =
            await queue.FirstOrDefaultAsync(cancellationToken);
        if (candidate is null)
        {
            return ClaimMutation(
                AnalysisClaimNextStatus.NoEligibleQueuedJob,
                NoEligibleQueuedJob,
                acknowledgement: new(
                    nameof(AnalysisClaimNextStatus.NoEligibleQueuedJob),
                    Snapshot: null,
                    NoEligibleQueuedJob,
                    now));
        }

        AnalysisJobSnapshot current =
            AnalysisJobPersistenceRowCodec.Decode(candidate);
        if (!MatchesAuthorization(
                current,
                request.Authorization,
                request.ExpectedSourceGeneration))
        {
            return ClaimMutation(
                AnalysisClaimNextStatus.LeaseConflict,
                BindingConflict,
                new JobAcknowledgementWrite(
                    nameof(AnalysisClaimNextStatus.LeaseConflict),
                    Snapshot: null,
                    BindingConflict,
                    now));
        }

        DateTimeOffset? casClock = GetTrustedNow();
        if (casClock is not DateTimeOffset casNow
            || casNow < now
            || casNow < authorization.EvaluatedAtUtc)
        {
            return ClaimMutation(
                AnalysisClaimNextStatus.Unknown,
                ClockInvalid,
                acknowledgement: null);
        }
        if (!AuthorizationWindowCurrent(authorization, casNow))
        {
            return ClaimMutation(
                AnalysisClaimNextStatus.Unauthorized,
                GrantExpired,
                new JobAcknowledgementWrite(
                    nameof(AnalysisClaimNextStatus.Unauthorized),
                    Snapshot: null,
                    GrantExpired,
                    casNow));
        }
        if (request.ClaimedAtUtc > casNow
            || request.ExpiresAtUtc <= casNow)
        {
            return ClaimMutation(
                AnalysisClaimNextStatus.LeaseConflict,
                ClaimTransitionTimeInvalid,
                new JobAcknowledgementWrite(
                    nameof(AnalysisClaimNextStatus.LeaseConflict),
                    Snapshot: null,
                    ClaimTransitionTimeInvalid,
                    casNow));
        }

        var claim = new AnalysisJobClaim(
            request.OwnerId,
            request.OwnershipToken,
            request.ClaimedAtUtc,
            request.ExpiresAtUtc);
        var transition = new AnalysisJobTransition(
            request.ClaimTransitionId,
            current.Job.JobId,
            current.Job.Revision,
            AnalysisJobTransitionKind.Claim,
            request.ClaimedAtUtc,
            NewClaim: claim);
        AnalysisJob claimed;
        try
        {
            claimed = AnalysisJobStateMachine.Apply(current.Job, transition);
        }
        catch (AnalysisContractException)
        {
            return ClaimMutation(
                AnalysisClaimNextStatus.LeaseConflict,
                InvalidTransition,
                new JobAcknowledgementWrite(
                    nameof(AnalysisClaimNextStatus.LeaseConflict),
                    Snapshot: null,
                    InvalidTransition,
                    casNow));
        }

        var next = new AnalysisJobSnapshot(
            current.Request,
            claimed,
            current.Authorization,
            current.AuthorizedEffectFingerprint);
        ApplyJobRow(context, candidate, next);
        AddTransition(
            context,
            transition,
            request.PayloadFingerprint,
            nameof(AnalysisJobTransitionStatus.Applied),
            resultReasonCode: null,
            casNow);
        return new(
            new AnalysisClaimNextResult(
                AnalysisClaimNextStatus.Claimed,
                next,
                ReasonCode: null),
            new JobAcknowledgementWrite(
                nameof(AnalysisClaimNextStatus.Claimed),
                next,
                ReasonCode: null,
                casNow));
    }

    private async Task<JobMutation<AnalysisLeaseRenewalResult>>
        RenewClaimCoreAsync(
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisLeaseRenewalRequest request,
            AnalysisGrantExecutionCapture capture,
            CancellationToken cancellationToken)
    {
        DateTimeOffset? trustedNow = GetTrustedNow();
        if (trustedNow is not DateTimeOffset now)
        {
            return RenewMutation(
                AnalysisLeaseRenewalStatus.Unknown,
                ClockInvalid,
                acknowledgement: null);
        }
        if (request.RenewedAtUtc == default
            || request.RenewedAtUtc > now)
        {
            return RenewMutation(
                AnalysisLeaseRenewalStatus.Unknown,
                InvalidRequest,
                acknowledgement: null);
        }

        JobAuthorizationCheck authorization =
            await ValidateAuthorizationAsync(
                context,
                transaction,
                request.Authorization,
                request.ExpectedSourceGeneration,
                capture,
                cancellationToken);
        if (!authorization.IsValid)
        {
            bool rejected =
                authorization.Status
                    != AnalysisGrantValidationStatus.Unknown;
            return RenewMutation(
                rejected
                    ? AnalysisLeaseRenewalStatus.Unauthorized
                    : AnalysisLeaseRenewalStatus.Unknown,
                authorization.ReasonCode ?? AuthorizationRejected,
                rejected
                    ? new JobAcknowledgementWrite(
                        nameof(AnalysisLeaseRenewalStatus.Unauthorized),
                        Snapshot: null,
                        authorization.ReasonCode ?? AuthorizationRejected,
                        now)
                    : null);
        }

        StoredJobReadResult stored = await ReadStoredJobAsync(
            context,
            request.JobId,
            trackChanges: true,
            cancellationToken);
        if (stored.Status == StoredJobReadStatus.Unknown)
        {
            return RenewMutation(
                AnalysisLeaseRenewalStatus.Unknown,
                stored.ReasonCode ?? ReadUnknown,
                acknowledgement: null);
        }
        if (stored.Job is not StoredJob active)
        {
            return RenewMutation(
                AnalysisLeaseRenewalStatus.ClaimMismatch,
                AnalysisPersistenceCode.ClaimMismatch,
                new JobAcknowledgementWrite(
                    nameof(AnalysisLeaseRenewalStatus.ClaimMismatch),
                    Snapshot: null,
                    AnalysisPersistenceCode.ClaimMismatch,
                    now));
        }
        if (active.Snapshot.Job.Revision != request.ExpectedRevision)
        {
            return RenewMutation(
                AnalysisLeaseRenewalStatus.RevisionConflict,
                RevisionConflict,
                new JobAcknowledgementWrite(
                    nameof(AnalysisLeaseRenewalStatus.RevisionConflict),
                    Snapshot: null,
                    RevisionConflict,
                    now));
        }
        AnalysisJobClaim? currentClaim = active.Snapshot.Job.Claim;
        if (currentClaim is null
            || currentClaim.OwnerId != request.OwnerId
            || currentClaim.OwnershipToken != request.OwnershipToken)
        {
            return RenewMutation(
                AnalysisLeaseRenewalStatus.ClaimMismatch,
                ClaimMismatch,
                new JobAcknowledgementWrite(
                    nameof(AnalysisLeaseRenewalStatus.ClaimMismatch),
                    Snapshot: null,
                    ClaimMismatch,
                    now));
        }
        if (now >= currentClaim.ExpiresAtUtc
            || request.RenewedAtUtc >= currentClaim.ExpiresAtUtc)
        {
            return RenewMutation(
                AnalysisLeaseRenewalStatus.LeaseExpired,
                LeaseExpired,
                new JobAcknowledgementWrite(
                    nameof(AnalysisLeaseRenewalStatus.LeaseExpired),
                    Snapshot: null,
                    LeaseExpired,
                    now));
        }
        if (!MatchesAuthorization(
                active.Snapshot,
                request.Authorization,
                request.ExpectedSourceGeneration))
        {
            return RenewMutation(
                AnalysisLeaseRenewalStatus.Unauthorized,
                BindingConflict,
                new JobAcknowledgementWrite(
                    nameof(AnalysisLeaseRenewalStatus.Unauthorized),
                    Snapshot: null,
                    BindingConflict,
                    now));
        }

        DateTimeOffset? casClock = GetTrustedNow();
        if (casClock is not DateTimeOffset casNow
            || casNow < now
            || casNow < authorization.EvaluatedAtUtc)
        {
            return RenewMutation(
                AnalysisLeaseRenewalStatus.Unknown,
                ClockInvalid,
                acknowledgement: null);
        }
        if (!AuthorizationWindowCurrent(authorization, casNow))
        {
            return RenewMutation(
                AnalysisLeaseRenewalStatus.Unauthorized,
                GrantExpired,
                new JobAcknowledgementWrite(
                    nameof(AnalysisLeaseRenewalStatus.Unauthorized),
                    Snapshot: null,
                    GrantExpired,
                    casNow));
        }
        if (request.RenewedAtUtc > casNow
            || request.ExpiresAtUtc <= casNow)
        {
            return RenewMutation(
                AnalysisLeaseRenewalStatus.LeaseExpired,
                ClaimTransitionTimeInvalid,
                new JobAcknowledgementWrite(
                    nameof(AnalysisLeaseRenewalStatus.LeaseExpired),
                    Snapshot: null,
                    ClaimTransitionTimeInvalid,
                    casNow));
        }
        if (casNow >= currentClaim.ExpiresAtUtc)
        {
            return RenewMutation(
                AnalysisLeaseRenewalStatus.LeaseExpired,
                LeaseExpired,
                new JobAcknowledgementWrite(
                    nameof(AnalysisLeaseRenewalStatus.LeaseExpired),
                    Snapshot: null,
                    LeaseExpired,
                    casNow));
        }

        var renewedClaim = new AnalysisJobClaim(
            request.OwnerId,
            request.OwnershipToken,
            currentClaim.ClaimedAtUtc,
            request.ExpiresAtUtc);
        var transition = new AnalysisJobTransition(
            request.TransitionId,
            active.Snapshot.Job.JobId,
            request.ExpectedRevision,
            AnalysisJobTransitionKind.RenewClaim,
            request.RenewedAtUtc,
            NewClaim: renewedClaim,
            ClaimOwnerId: request.OwnerId,
            OwnershipToken: request.OwnershipToken);
        AnalysisJob renewed;
        try
        {
            renewed = AnalysisJobStateMachine.Apply(
                active.Snapshot.Job,
                transition);
        }
        catch (AnalysisContractException)
        {
            return RenewMutation(
                AnalysisLeaseRenewalStatus.ClaimMismatch,
                InvalidTransition,
                new JobAcknowledgementWrite(
                    nameof(AnalysisLeaseRenewalStatus.ClaimMismatch),
                    Snapshot: null,
                    InvalidTransition,
                    casNow));
        }

        var next = new AnalysisJobSnapshot(
            active.Snapshot.Request,
            renewed,
            active.Snapshot.Authorization,
            active.Snapshot.AuthorizedEffectFingerprint);
        ApplyJobRow(context, active.Row, next);
        AddTransition(
            context,
            transition,
            request.PayloadFingerprint,
            nameof(AnalysisJobTransitionStatus.Applied),
            resultReasonCode: null,
            casNow);
        return new(
            new AnalysisLeaseRenewalResult(
                AnalysisLeaseRenewalStatus.Renewed,
                next,
                ReasonCode: null),
            new JobAcknowledgementWrite(
                nameof(AnalysisLeaseRenewalStatus.Renewed),
                next,
                ReasonCode: null,
                casNow));
    }

    private async Task<JobMutation<AnalysisJobTransitionResult>>
        StartCoreAsync(
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisStartRequest request,
            AnalysisGrantExecutionCapture capture,
            CancellationToken cancellationToken)
    {
        JobAuthorizationCheck authorization =
            await ValidateAuthorizationAsync(
                context,
                transaction,
                request.Authorization,
                request.ExpectedSourceGeneration,
                capture,
                cancellationToken);
        if (!authorization.IsValid)
        {
            return TransitionAuthorizationFailure(
                authorization);
        }

        return await ApplyGrantedTransitionAsync(
            context,
            request.Transition,
            request.PayloadFingerprint,
            request.Authorization,
            request.ExpectedSourceGeneration,
            authorization,
            capture,
            cancellationToken);
    }

    private async Task<JobMutation<AnalysisJobTransitionResult>>
        ResumeCoreAsync(
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisResumeRequest request,
            AnalysisGrantExecutionCapture capture,
            CancellationToken cancellationToken)
    {
        JobAuthorizationCheck authorization =
            await ValidateAuthorizationAsync(
                context,
                transaction,
                request.Authorization,
                request.ExpectedSourceGeneration,
                capture,
                cancellationToken);
        if (!authorization.IsValid)
        {
            return TransitionAuthorizationFailure(
                authorization);
        }

        return await ApplyGrantedTransitionAsync(
            context,
            request.Transition,
            request.PayloadFingerprint,
            request.Authorization,
            request.ExpectedSourceGeneration,
            authorization,
            capture,
            cancellationToken);
    }

    private async Task<JobMutation<AnalysisJobTransitionResult>>
        ControlCoreAsync(
            IAnalysisGrantPersistenceSpaceUse spaceUse,
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisJobControlRequest request,
            AnalysisGrantExecutionCapture capture,
            CancellationToken cancellationToken)
    {
        if (!_hasIndependentControlAuthorityGate)
        {
            return TransitionMutation(
                AnalysisJobTransitionStatus.Unknown,
                MissingAnalysisJobControlAuthorityGate.UnavailableReason,
                acknowledgement: null);
        }
        DateTimeOffset? trustedNow = GetTrustedNow();
        if (trustedNow is not DateTimeOffset now)
        {
            return TransitionMutation(
                AnalysisJobTransitionStatus.Unknown,
                ClockInvalid,
                acknowledgement: null);
        }
        if (request.Transition.RecordedAtUtc == default
            || request.Transition.RecordedAtUtc > now)
        {
            return TransitionMutation(
                AnalysisJobTransitionStatus.InvalidTransition,
                TransitionTimeInvalid,
                acknowledgement: new(
                    nameof(AnalysisJobTransitionStatus.InvalidTransition),
                    Snapshot: null,
                    TransitionTimeInvalid,
                    now));
        }
        if (now < request.Authority.IssuedAtUtc
            || now >= request.Authority.ExpiresAtUtc)
        {
            return TransitionMutation(
                AnalysisJobTransitionStatus.Unauthorized,
                ControlAuthorityExpired,
                acknowledgement: new(
                    nameof(AnalysisJobTransitionStatus.Unauthorized),
                    Snapshot: null,
                    ControlAuthorityExpired,
                    now));
        }

        StoredJobReadResult stored = await ReadStoredJobAsync(
            context,
            request.Transition.JobId,
            trackChanges: true,
            cancellationToken);
        if (stored.Status == StoredJobReadStatus.Unknown)
        {
            return TransitionMutation(
                AnalysisJobTransitionStatus.Unknown,
                stored.ReasonCode ?? ReadUnknown,
                acknowledgement: null);
        }
        if (stored.Job is not StoredJob current)
        {
            return TransitionMutation(
                AnalysisJobTransitionStatus.InvalidTransition,
                AnalysisPersistenceCode.InvalidRequest,
                acknowledgement: new(
                    nameof(AnalysisJobTransitionStatus.InvalidTransition),
                    Snapshot: null,
                    AnalysisPersistenceCode.InvalidRequest,
                    now));
        }

        AnalysisGrantPersistenceGateResult<
            IAnalysisJobControlAuthorization> authorizationResult =
            await AcquireControlAuthorityAsync(
                spaceUse,
                context,
                transaction,
                current.Snapshot,
                request,
                now,
                capture,
                cancellationToken);
        if (authorizationResult.Status
                != AnalysisGrantPersistenceGateStatus.Verified
            || authorizationResult.Value is not
                IAnalysisJobControlAuthorization authorization)
        {
            bool rejected =
                authorizationResult.Status
                    == AnalysisGrantPersistenceGateStatus.Unauthorized;
            string reasonCode = authorizationResult.ReasonCode
                ?? MissingAnalysisJobControlAuthorityGate
                    .UnavailableReason;
            return TransitionMutation(
                rejected
                    ? AnalysisJobTransitionStatus.Unauthorized
                    : AnalysisJobTransitionStatus.Unknown,
                reasonCode,
                rejected
                    ? new JobAcknowledgementWrite(
                        nameof(AnalysisJobTransitionStatus.Unauthorized),
                        Snapshot: null,
                        reasonCode,
                        now)
                    : null);
        }

        try
        {
            DateTimeOffset? postGateClock = GetTrustedNow();
            if (postGateClock is not DateTimeOffset postGateNow
                || postGateNow < now)
            {
                await TryDisposeAsync(
                    authorization,
                    AnalysisGrantExecutionCleanupStage.WriteAuthorization,
                    capture);
                return TransitionMutation(
                    AnalysisJobTransitionStatus.Unknown,
                    ClockInvalid,
                    acknowledgement: null);
            }
            if (postGateNow < request.Authority.IssuedAtUtc
                || postGateNow >= request.Authority.ExpiresAtUtc)
            {
                bool authorizationClosed = await TryDisposeAsync(
                    authorization,
                    AnalysisGrantExecutionCleanupStage.WriteAuthorization,
                    capture);
                return TransitionMutation(
                    authorizationClosed
                        ? AnalysisJobTransitionStatus.Unauthorized
                        : AnalysisJobTransitionStatus.Unknown,
                    ControlAuthorityExpired,
                    acknowledgement: authorizationClosed
                        ? new JobAcknowledgementWrite(
                            nameof(AnalysisJobTransitionStatus.Unauthorized),
                            Snapshot: null,
                            ControlAuthorityExpired,
                            postGateNow)
                        : null);
            }
            if (!MatchesControlAuthorization(
                    authorization,
                    current.Snapshot,
                    request))
            {
                await TryDisposeAsync(
                    authorization,
                    AnalysisGrantExecutionCleanupStage.WriteAuthorization,
                    capture);
                capture.ObservePrimary(
                    ControlAuthorityInvalid,
                    cause: null);
                return TransitionMutation(
                    AnalysisJobTransitionStatus.Unknown,
                    ControlAuthorityInvalid,
                    acknowledgement: null);
            }
            return ApplyTransition(
                context,
                current,
                request.Transition,
                request.PayloadFingerprint,
                postGateNow) with
            {
                RetainedAuthorization = authorization
            };
        }
        catch
        {
            await TryDisposeAsync(
                authorization,
                AnalysisGrantExecutionCleanupStage.WriteAuthorization,
                capture);
            throw;
        }
    }

    private async Task<JobMutation<AnalysisJobTransitionResult>>
        ApplyGrantedTransitionAsync(
            MediaDesktopDbContext context,
            AnalysisJobTransition transition,
            string operationFingerprint,
            AnalysisGrantValidationRequest authorization,
            AnalysisGrantSourceGeneration expectedSourceGeneration,
            JobAuthorizationCheck authorizationCheck,
            AnalysisGrantExecutionCapture capture,
            CancellationToken cancellationToken)
    {
        DateTimeOffset? trustedNow = GetTrustedNow();
        if (trustedNow is not DateTimeOffset now
            || now < authorizationCheck.EvaluatedAtUtc)
        {
            return TransitionMutation(
                AnalysisJobTransitionStatus.Unknown,
                ClockInvalid,
                acknowledgement: null);
        }
        if (transition.RecordedAtUtc == default
            || transition.RecordedAtUtc > now)
        {
            return TransitionMutation(
                AnalysisJobTransitionStatus.InvalidTransition,
                TransitionTimeInvalid,
                acknowledgement: new(
                    nameof(AnalysisJobTransitionStatus.InvalidTransition),
                    Snapshot: null,
                    TransitionTimeInvalid,
                    now));
        }
        StoredJobReadResult stored = await ReadStoredJobAsync(
            context,
            transition.JobId,
            trackChanges: true,
            cancellationToken);
        if (stored.Status == StoredJobReadStatus.Unknown)
        {
            return TransitionMutation(
                AnalysisJobTransitionStatus.Unknown,
                stored.ReasonCode ?? ReadUnknown,
                acknowledgement: null);
        }
        if (stored.Job is not StoredJob current)
        {
            return TransitionMutation(
                AnalysisJobTransitionStatus.InvalidTransition,
                AnalysisPersistenceCode.InvalidRequest,
                acknowledgement: new(
                    nameof(AnalysisJobTransitionStatus.InvalidTransition),
                    Snapshot: null,
                    AnalysisPersistenceCode.InvalidRequest,
                    now));
        }
        if (!MatchesAuthorization(
                current.Snapshot,
                authorization,
                expectedSourceGeneration))
        {
            return TransitionMutation(
                AnalysisJobTransitionStatus.Unauthorized,
                BindingConflict,
                acknowledgement: new(
                    nameof(AnalysisJobTransitionStatus.Unauthorized),
                    Snapshot: null,
                    BindingConflict,
                    now));
        }

        DateTimeOffset? casClock = GetTrustedNow();
        if (casClock is not DateTimeOffset casNow
            || casNow < now
            || casNow < authorizationCheck.EvaluatedAtUtc)
        {
            return TransitionMutation(
                AnalysisJobTransitionStatus.Unknown,
                ClockInvalid,
                acknowledgement: null);
        }
        if (!AuthorizationWindowCurrent(authorizationCheck, casNow))
        {
            return TransitionMutation(
                AnalysisJobTransitionStatus.Unauthorized,
                GrantExpired,
                acknowledgement: new(
                    nameof(AnalysisJobTransitionStatus.Unauthorized),
                    Snapshot: null,
                    GrantExpired,
                    casNow));
        }

        return ApplyTransition(
            context,
            current,
            transition,
            operationFingerprint,
            casNow);
    }

    private JobMutation<AnalysisJobTransitionResult> ApplyTransition(
        MediaDesktopDbContext context,
        StoredJob current,
        AnalysisJobTransition transition,
        string operationFingerprint,
        DateTimeOffset now)
    {
        if (transition.JobId != current.Snapshot.Job.JobId
            || transition.TransitionId == Guid.Empty)
        {
            return TransitionFailure(
                AnalysisJobTransitionStatus.InvalidTransition,
                InvalidTransition,
                now);
        }
        if (transition.ExpectedRevision != current.Snapshot.Job.Revision)
        {
            return TransitionFailure(
                AnalysisJobTransitionStatus.RevisionConflict,
                RevisionConflict,
                now);
        }

        AnalysisJobClaim? claim = current.Snapshot.Job.Claim;
        if (RequiresClaim(current.Snapshot.Job.State, transition.Kind)
            && (claim is null
                || transition.ClaimOwnerId != claim.OwnerId
                || transition.OwnershipToken != claim.OwnershipToken))
        {
            return TransitionFailure(
                AnalysisJobTransitionStatus.ClaimMismatch,
                ClaimMismatch,
                now);
        }
        if (RequiresClaim(current.Snapshot.Job.State, transition.Kind)
            && claim is not null
            && (now >= claim.ExpiresAtUtc
                || transition.RecordedAtUtc >= claim.ExpiresAtUtc))
        {
            return TransitionFailure(
                AnalysisJobTransitionStatus.ClaimMismatch,
                LeaseExpired,
                now);
        }

        AnalysisJob updated;
        try
        {
            updated = AnalysisJobStateMachine.Apply(
                current.Snapshot.Job,
                transition);
        }
        catch (AnalysisContractException)
        {
            return TransitionFailure(
                AnalysisJobTransitionStatus.InvalidTransition,
                InvalidTransition,
                now);
        }

        var next = new AnalysisJobSnapshot(
            current.Snapshot.Request,
            updated,
            current.Snapshot.Authorization,
            current.Snapshot.AuthorizedEffectFingerprint);
        ApplyJobRow(context, current.Row, next);
        AddTransition(
            context,
            transition,
            operationFingerprint,
            nameof(AnalysisJobTransitionStatus.Applied),
            resultReasonCode: null,
            now);
        return new(
            new AnalysisJobTransitionResult(
                AnalysisJobTransitionStatus.Applied,
                next,
                ReasonCode: null),
            new JobAcknowledgementWrite(
                nameof(AnalysisJobTransitionStatus.Applied),
                next,
                ReasonCode: null,
                now));
    }

    private JobMutation<AnalysisJobTransitionResult>
        TransitionAuthorizationFailure(
            JobAuthorizationCheck authorization)
    {
        bool rejected =
            authorization.Status
                != AnalysisGrantValidationStatus.Unknown;
        string reasonCode =
            authorization.ReasonCode ?? AuthorizationRejected;
        DateTimeOffset acknowledgementAtUtc = default;
        if (rejected)
        {
            if (GetTrustedNow() is not DateTimeOffset acknowledgementTime)
            {
                return TransitionMutation(
                    AnalysisJobTransitionStatus.Unknown,
                    ClockInvalid,
                    acknowledgement: null);
            }
            acknowledgementAtUtc = acknowledgementTime;
        }
        return new(
            new AnalysisJobTransitionResult(
                rejected
                    ? AnalysisJobTransitionStatus.Unauthorized
                    : AnalysisJobTransitionStatus.Unknown,
                Snapshot: null,
                reasonCode),
            rejected
                ? new JobAcknowledgementWrite(
                    nameof(AnalysisJobTransitionStatus.Unauthorized),
                    Snapshot: null,
                    reasonCode,
                    acknowledgementAtUtc)
                : null);
    }

    private static JobMutation<AnalysisJobTransitionResult>
        TransitionFailure(
            AnalysisJobTransitionStatus status,
            string reasonCode,
            DateTimeOffset now) =>
        new(
            new AnalysisJobTransitionResult(
                status,
                Snapshot: null,
                reasonCode),
            new JobAcknowledgementWrite(
                status.ToString(),
                Snapshot: null,
                reasonCode,
                now));

    private static JobMutation<AnalysisJobTransitionResult>
        TransitionMutation(
            AnalysisJobTransitionStatus status,
            string? reasonCode,
            JobAcknowledgementWrite? acknowledgement) =>
        new(
            new AnalysisJobTransitionResult(
                status,
                Snapshot: null,
                reasonCode),
            acknowledgement);

    private async Task<JobAuthorizationCheck>
        ValidateAuthorizationAsync(
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisGrantValidationRequest request,
            AnalysisGrantSourceGeneration expectedSourceGeneration,
            AnalysisGrantExecutionCapture capture,
            CancellationToken cancellationToken)
    {
        DateTimeOffset? trustedNow = GetTrustedNow();
        if (trustedNow is not DateTimeOffset evaluatedAtUtc)
        {
            return new(
                AnalysisGrantValidationStatus.Unknown,
                Grant: null,
                ClockInvalid,
                EvaluatedAtUtc: default,
                ScopeExpiresAtUtc: null);
        }

        AnalysisGrantValidationResult? requestFailure =
            AnalysisGrantTransactionValidator.ValidateRequest(
                request,
                _spaceId,
                evaluatedAtUtc);
        if (requestFailure is not null)
        {
            return new(
                requestFailure.Status,
                requestFailure.ValidatedGrant,
                requestFailure.ReasonCode,
                evaluatedAtUtc,
                ScopeExpiresAtUtc: null);
        }

        AnalysisSourceGenerationPersistenceRow? generationRow = await context
            .Set<AnalysisSourceGenerationPersistenceRow>()
            .AsNoTracking()
            .SingleOrDefaultAsync(
                row => row.SpaceId == _spaceId.Value,
                cancellationToken);
        if (generationRow is null)
        {
            return new(
                AnalysisGrantValidationStatus.Unknown,
                Grant: null,
                SourceGenerationMissing,
                evaluatedAtUtc,
                ScopeExpiresAtUtc: null);
        }
        AnalysisGrantSourceGeneration currentGeneration =
            AnalysisGrantPersistenceRowCodec
                .DecodeGeneration(generationRow)
                .Generation;
        if (currentGeneration != expectedSourceGeneration)
        {
            return new(
                AnalysisGrantValidationStatus.SourceChanged,
                Grant: null,
                SourceGenerationChanged,
                evaluatedAtUtc,
                ScopeExpiresAtUtc: null);
        }

        AnalysisGrantTransactionValidation validation =
            await AnalysisGrantTransactionValidator.ValidateAsync(
                context,
                transaction,
                _spaceId,
                request,
                evaluatedAtUtc,
                capture,
                cancellationToken);
        DateTimeOffset? finalEvaluatedAtUtc = GetTrustedNow();
        if (finalEvaluatedAtUtc is not DateTimeOffset finalTime)
        {
            return new(
                AnalysisGrantValidationStatus.Unknown,
                Grant: null,
                ClockInvalid,
                evaluatedAtUtc,
                ScopeExpiresAtUtc: null);
        }
        AnalysisGrantValidationResult final =
            AnalysisGrantTransactionValidator.FinalizePostTime(
                validation.Result,
                validation.ScopeExpiresAtUtc,
                evaluatedAtUtc,
                finalTime);
        if (final.Status != AnalysisGrantValidationStatus.Valid
            || final.ValidatedGrant is not AnalysisGrant grant)
        {
            return new(
                final.Status,
                final.ValidatedGrant,
                final.ReasonCode,
                finalTime,
                validation.ScopeExpiresAtUtc);
        }
        if (!GrantMatchesRequest(grant, request))
        {
            return new(
                AnalysisGrantValidationStatus.ScopeMismatch,
                Grant: null,
                BindingConflict,
                finalTime,
                validation.ScopeExpiresAtUtc);
        }
        return new(
            AnalysisGrantValidationStatus.Valid,
            grant,
            ReasonCode: null,
            finalTime,
            validation.ScopeExpiresAtUtc);
    }

    private async Task<
        AnalysisGrantPersistenceGateResult<
            IAnalysisJobControlAuthorization>>
        AcquireControlAuthorityAsync(
            IAnalysisGrantPersistenceSpaceUse spaceUse,
            MediaDesktopDbContext context,
            IDbContextTransaction transaction,
            AnalysisJobSnapshot current,
            AnalysisJobControlRequest request,
            DateTimeOffset trustedNowUtc,
            AnalysisGrantExecutionCapture capture,
            CancellationToken cancellationToken)
    {
        AnalysisGrantPersistenceGateResult<
            IAnalysisJobControlAuthorization> result =
            await AcquireValidatedAsync(
                _controlAuthorityGate.AuthorizeAsync(
                    _spaceId,
                    spaceUse,
                    context,
                    transaction,
                    current,
                    request,
                    trustedNowUtc,
                    cancellationToken),
                authorization => MatchesControlAuthorization(
                    authorization,
                    current,
                    request),
                ControlAuthorityInvalid,
                capture,
                AnalysisGrantExecutionCleanupStage.WriteAuthorization);
        return result;
    }

    private bool MatchesControlAuthorization(
        IAnalysisJobControlAuthorization authorization,
        AnalysisJobSnapshot current,
        AnalysisJobControlRequest request) =>
        authorization.BoundRequest == request
        && authorization.ExpectedJobRevision
            == request.Transition.ExpectedRevision
        && request.Transition.ExpectedRevision == current.Job.Revision
        && authorization.BoundRequest.Authority.SpaceId == _spaceId.Value
        && authorization.BoundRequest.Authority.JobId
            == current.Job.JobId
        && authorization.BoundRequest.Transition.JobId
            == current.Job.JobId
        && request.Authority.JobId == current.Job.JobId
        && request.Authority.SpaceId == _spaceId.Value
        && request.Transition.Kind
            is AnalysisJobTransitionKind.CancelQueued
            or AnalysisJobTransitionKind.CancelInterrupted
            or AnalysisJobTransitionKind.RequestCancellation
            or AnalysisJobTransitionKind.ConfirmCancellation
            or AnalysisJobTransitionKind.Interrupt
            or AnalysisJobTransitionKind.Fail
            or AnalysisJobTransitionKind.ReconcileAfterRestart
            or AnalysisJobTransitionKind.MarkStale;

    private bool MatchesAuthorization(
        AnalysisJobSnapshot snapshot,
        AnalysisGrantValidationRequest request,
        AnalysisGrantSourceGeneration expectedSourceGeneration)
    {
        return snapshot.Job.Intent.SpaceId == _spaceId.Value
            && snapshot.Authorization.Target.SpaceId == _spaceId.Value
            && snapshot.Authorization.GrantId == request.GrantId
            && snapshot.Authorization.Target == request.Target
            && snapshot.Job.Intent.Locator == request.Locator
            && snapshot.Job.Intent.Processor.Capability
                == request.Capability
            && snapshot.Job.Intent.MatchesCurrentInput(request.Target)
            && snapshot.Authorization.Generation
                == expectedSourceGeneration;
    }

    private static bool GrantMatchesRequest(
        AnalysisGrant grant,
        AnalysisGrantValidationRequest request) =>
        grant.GrantId == request.GrantId
        && grant.Target == request.Target
        && grant.Locator == request.Locator
        && grant.Capabilities.Contains(request.Capability);

    private static bool AuthorizationWindowCurrent(
        JobAuthorizationCheck authorization,
        DateTimeOffset now) =>
        authorization.Grant is AnalysisGrant grant
        && authorization.ScopeExpiresAtUtc
            is DateTimeOffset scopeExpiresAtUtc
        && now < grant.ExpiresAtUtc
        && now < scopeExpiresAtUtc;

    private static bool RequiresClaim(
        AnalysisJobState state,
        AnalysisJobTransitionKind kind) =>
        kind is
            AnalysisJobTransitionKind.Start
            or AnalysisJobTransitionKind.RequestCancellation
            or AnalysisJobTransitionKind.ConfirmCancellation
            or AnalysisJobTransitionKind.Interrupt
            or AnalysisJobTransitionKind.Complete
            or AnalysisJobTransitionKind.Fail
            or AnalysisJobTransitionKind.RenewClaim
        || (kind == AnalysisJobTransitionKind.CancelQueued
            && state == AnalysisJobState.Claimed)
        || (kind == AnalysisJobTransitionKind.MarkStale
            && state is
                AnalysisJobState.Claimed
                or AnalysisJobState.Running
                or AnalysisJobState.Cancelling);

    private static bool IsCoalescibleState(AnalysisJobState state) =>
        state is
            AnalysisJobState.Queued
            or AnalysisJobState.Claimed
            or AnalysisJobState.Running
            or AnalysisJobState.Cancelling;

    private static void ApplyJobRow(
        MediaDesktopDbContext context,
        AnalysisJobPersistenceRow current,
        AnalysisJobSnapshot next)
    {
        AnalysisJobPersistenceRow encoded =
            AnalysisJobPersistenceRowCodec.Encode(next);
        context.Entry(current).CurrentValues.SetValues(encoded);
    }

    private static void AddTransition(
        MediaDesktopDbContext context,
        AnalysisJobTransition transition,
        string operationFingerprint,
        string resultStatus,
        string? resultReasonCode,
        DateTimeOffset now)
    {
        context.AnalysisJobTransitions.Add(
            AnalysisJobOperationPersistenceRowCodec.EncodeTransition(
                transition,
                operationFingerprint,
                checked(transition.ExpectedRevision + 1),
                resultStatus,
                resultReasonCode,
                now));
    }

    private async Task<StoredJobReadResult> ReadStoredJobAsync(
        MediaDesktopDbContext context,
        Guid jobId,
        bool trackChanges,
        CancellationToken cancellationToken)
    {
        IQueryable<AnalysisJobPersistenceRow> query = context.AnalysisJobs;
        if (!trackChanges)
        {
            query = query.AsNoTracking();
        }
        AnalysisJobPersistenceRow? row = await query.SingleOrDefaultAsync(
            value => value.JobId == jobId,
            cancellationToken);
        if (row is null)
        {
            return StoredJobReadResult.NotFound();
        }
        if (row.IntentSpaceId != _spaceId.Value
            || row.AuthorizationSpaceId != _spaceId.Value)
        {
            return StoredJobReadResult.Unknown(CrossSpaceJob);
        }

        AnalysisJobSnapshot snapshot =
            AnalysisJobPersistenceRowCodec.Decode(row);
        if (snapshot.Job.Intent.SpaceId != row.IntentSpaceId
            || snapshot.Authorization.Target.SpaceId
                != row.AuthorizationSpaceId)
        {
            return StoredJobReadResult.Unknown(CrossSpaceJob);
        }
        return StoredJobReadResult.Found(
            new StoredJob(row, snapshot));
    }

    private static AnalysisJobRequestResult ReplayRequest(
        AnalysisJobAcknowledgementData acknowledgement,
        AnalysisAuthorizedJobRequest request,
        string operationFingerprint)
    {
        if (acknowledgement.OperationFamily
                != AnalysisJobOperationFamily.Request)
        {
            return RequestResult(
                AnalysisJobRequestStatus.Conflict,
                OperationFamilyConflict);
        }
        if (!string.Equals(
                acknowledgement.PayloadFingerprint,
                operationFingerprint,
                StringComparison.Ordinal))
        {
            if (acknowledgement.Snapshot
                    is not AnalysisJobSnapshot snapshot)
            {
                return RequestResult(
                    AnalysisJobRequestStatus.Conflict,
                    RequestConflict);
            }
            if (!string.Equals(
                    snapshot.Request.PayloadFingerprint,
                    request.Request.PayloadFingerprint,
                    StringComparison.Ordinal))
            {
                return RequestResult(
                    AnalysisJobRequestStatus.Conflict,
                    RequestConflict);
            }
            return RequestResult(
                AnalysisJobRequestStatus.BindingConflict,
                BindingConflict);
        }
        if (!TryParseStatus(
                acknowledgement.ResultStatus,
                out AnalysisJobRequestStatus status))
        {
            return RequestResult(
                AnalysisJobRequestStatus.Unknown,
                OperationReadUnknown);
        }
        if (status is
            AnalysisJobRequestStatus.Created
            or AnalysisJobRequestStatus.Idempotent
            or AnalysisJobRequestStatus.Coalesced)
        {
            return acknowledgement.Snapshot is AnalysisJobSnapshot snapshot
                ? new AnalysisJobRequestResult(
                    AnalysisJobRequestStatus.Idempotent,
                    snapshot,
                    ReasonCode: null)
                : RequestResult(
                    AnalysisJobRequestStatus.Unknown,
                    OperationReadUnknown);
        }
        return new AnalysisJobRequestResult(
            status,
            Snapshot: null,
            acknowledgement.ReasonCode);
    }

    private static AnalysisClaimNextResult ReplayClaim(
        AnalysisJobAcknowledgementData acknowledgement,
        AnalysisClaimNextRequest request)
    {
        if (acknowledgement.OperationFamily
                != AnalysisJobOperationFamily.Claim
            || !string.Equals(
                acknowledgement.PayloadFingerprint,
                request.PayloadFingerprint,
                StringComparison.Ordinal))
        {
            return ClaimResult(
                AnalysisClaimNextStatus.LeaseConflict,
                DuplicateConflict);
        }
        if (!TryParseStatus(
                acknowledgement.ResultStatus,
                out AnalysisClaimNextStatus status))
        {
            return ClaimResult(
                AnalysisClaimNextStatus.Unknown,
                OperationReadUnknown);
        }
        if (status is
            AnalysisClaimNextStatus.Claimed
            or AnalysisClaimNextStatus.ClaimReplayed)
        {
            return acknowledgement.Snapshot is AnalysisJobSnapshot snapshot
                ? new AnalysisClaimNextResult(
                    AnalysisClaimNextStatus.ClaimReplayed,
                    snapshot,
                    ReasonCode: null)
                : ClaimResult(
                    AnalysisClaimNextStatus.Unknown,
                    OperationReadUnknown);
        }
        return new AnalysisClaimNextResult(
            status,
            Snapshot: null,
            acknowledgement.ReasonCode);
    }

    private static AnalysisLeaseRenewalResult ReplayRenew(
        AnalysisJobAcknowledgementData acknowledgement,
        AnalysisLeaseRenewalRequest request)
    {
        if (acknowledgement.OperationFamily
                != AnalysisJobOperationFamily.RenewClaim
            || !string.Equals(
                acknowledgement.PayloadFingerprint,
                request.PayloadFingerprint,
                StringComparison.Ordinal))
        {
            return RenewResult(
                AnalysisLeaseRenewalStatus.Unknown,
                DuplicateConflict);
        }
        if (!TryParseStatus(
                acknowledgement.ResultStatus,
                out AnalysisLeaseRenewalStatus status))
        {
            return RenewResult(
                AnalysisLeaseRenewalStatus.Unknown,
                OperationReadUnknown);
        }
        if (status is
            AnalysisLeaseRenewalStatus.Renewed
            or AnalysisLeaseRenewalStatus.Replayed)
        {
            return acknowledgement.Snapshot is AnalysisJobSnapshot snapshot
                ? new AnalysisLeaseRenewalResult(
                    AnalysisLeaseRenewalStatus.Replayed,
                    snapshot,
                    ReasonCode: null)
                : RenewResult(
                    AnalysisLeaseRenewalStatus.Unknown,
                    OperationReadUnknown);
        }
        return new AnalysisLeaseRenewalResult(
            status,
            Snapshot: null,
            acknowledgement.ReasonCode);
    }

    private static AnalysisJobTransitionResult ReplayTransition(
        AnalysisJobAcknowledgementData acknowledgement,
        string payloadFingerprint)
    {
        if (acknowledgement.OperationFamily
                != AnalysisJobOperationFamily.Transition
            || !string.Equals(
                acknowledgement.PayloadFingerprint,
                payloadFingerprint,
                StringComparison.Ordinal))
        {
            return TransitionResult(
                AnalysisJobTransitionStatus.DuplicateConflict,
                DuplicateConflict);
        }
        if (!TryParseStatus(
                acknowledgement.ResultStatus,
                out AnalysisJobTransitionStatus status))
        {
            return TransitionResult(
                AnalysisJobTransitionStatus.Unknown,
                OperationReadUnknown);
        }
        if (status is
            AnalysisJobTransitionStatus.Applied
            or AnalysisJobTransitionStatus.Replayed)
        {
            return acknowledgement.Snapshot is AnalysisJobSnapshot snapshot
                ? new AnalysisJobTransitionResult(
                    AnalysisJobTransitionStatus.Replayed,
                    snapshot,
                    ReasonCode: null)
                : TransitionResult(
                    AnalysisJobTransitionStatus.Unknown,
                    OperationReadUnknown);
        }
        return new AnalysisJobTransitionResult(
            status,
            Snapshot: null,
            acknowledgement.ReasonCode);
    }

    private static bool TryParseStatus<T>(
        string value,
        out T status)
        where T : struct, Enum
    {
        if (!Enum.TryParse(
                value,
                ignoreCase: false,
                out status))
        {
            return false;
        }
        return Enum.IsDefined(status);
    }

    private static string ComputeRequestOperationFingerprint(
        AnalysisAuthorizedJobRequest request)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                Text(
                    "effectFingerprint",
                    request.EffectFingerprint),
                Text(
                    "requestFingerprint",
                    request.Request.PayloadFingerprint),
                Text(
                    "requestId",
                    request.Request.RequestId)
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.job.operation.request.v1\n{canonical}");
    }

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        string value) =>
        new(
            name,
            AnalysisCanonicalValue.FromString(value));

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        Guid value) =>
        Text(name, value.ToString("N"));

    private DateTimeOffset? GetTrustedNow()
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        return IsTrustedUtc(now) ? now : null;
    }

    private static JobMutation<AnalysisJobRequestResult>
        RequestMutation(
            AnalysisJobRequestStatus status,
            string? reasonCode,
            JobAcknowledgementWrite? acknowledgement) =>
        new(
            new AnalysisJobRequestResult(
                status,
                Snapshot: null,
                reasonCode),
            acknowledgement);

    private static JobMutation<AnalysisClaimNextResult>
        ClaimMutation(
            AnalysisClaimNextStatus status,
            string? reasonCode,
            JobAcknowledgementWrite? acknowledgement) =>
        new(
            new AnalysisClaimNextResult(
                status,
                Snapshot: null,
                reasonCode),
            acknowledgement);

    private static JobMutation<AnalysisLeaseRenewalResult>
        RenewMutation(
            AnalysisLeaseRenewalStatus status,
            string? reasonCode,
            JobAcknowledgementWrite? acknowledgement) =>
        new(
            new AnalysisLeaseRenewalResult(
                status,
                Snapshot: null,
                reasonCode),
            acknowledgement);

    private static AnalysisJobRequestResult RequestResult(
        AnalysisJobRequestStatus status,
        string? reasonCode) =>
        new(status, Snapshot: null, reasonCode);

    private static AnalysisClaimNextResult ClaimResult(
        AnalysisClaimNextStatus status,
        string? reasonCode) =>
        new(status, Snapshot: null, reasonCode);

    private static AnalysisLeaseRenewalResult RenewResult(
        AnalysisLeaseRenewalStatus status,
        string? reasonCode) =>
        new(status, Snapshot: null, reasonCode);

    private static AnalysisJobTransitionResult TransitionResult(
        AnalysisJobTransitionStatus status,
        string? reasonCode) =>
        new(status, Snapshot: null, reasonCode);

    private sealed record JobAuthorizationCheck(
        AnalysisGrantValidationStatus Status,
        AnalysisGrant? Grant,
        string? ReasonCode,
        DateTimeOffset EvaluatedAtUtc,
        DateTimeOffset? ScopeExpiresAtUtc)
    {
        internal bool IsValid =>
            Status == AnalysisGrantValidationStatus.Valid
            && Grant is not null;
    }

    private enum StoredJobReadStatus
    {
        Found,
        NotFound,
        Unknown
    }

    private sealed record StoredJob(
        AnalysisJobPersistenceRow Row,
        AnalysisJobSnapshot Snapshot);

    private sealed record StoredJobReadResult(
        StoredJobReadStatus Status,
        StoredJob? Job,
        string? ReasonCode)
    {
        internal static StoredJobReadResult Found(StoredJob job) =>
            new(StoredJobReadStatus.Found, job, ReasonCode: null);

        internal static StoredJobReadResult NotFound() =>
            new(
                StoredJobReadStatus.NotFound,
                Job: null,
                ReasonCode: null);

        internal static StoredJobReadResult Unknown(string reasonCode) =>
            new(
                StoredJobReadStatus.Unknown,
                Job: null,
                reasonCode);
    }
}
