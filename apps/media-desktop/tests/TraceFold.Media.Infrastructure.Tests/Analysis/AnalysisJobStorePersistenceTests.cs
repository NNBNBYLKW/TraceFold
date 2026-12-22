using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Persistence.Analysis;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Analysis;

public sealed class AnalysisJobStorePersistenceTests
{
    private static readonly DateTimeOffset ScopeStartsAtUtc =
        new(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ConfirmationAtUtc =
        ScopeStartsAtUtc.AddMinutes(5);

    private static readonly DateTimeOffset EvaluationAtUtc =
        ScopeStartsAtUtc.AddMinutes(10);

    [Fact]
    public async Task Find_and_FindQueued_are_state_and_space_bound()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(token);
        EfAnalysisJobStore store = environment.CreateStore();
        AnalysisAuthorizedJobRequest request =
            environment.CreateAuthorizedRequest();
        AnalysisJobRequestResult accepted =
            await store.AcceptRequestAsync(request, token);
        AnalysisJobSnapshot queued =
            Assert.IsType<AnalysisJobSnapshot>(accepted.Snapshot);

        AnalysisJobReadResult found =
            await store.FindAsync(queued.Job.JobId, token);
        AnalysisJobReadResult queuedFound =
            await store.FindQueuedAsync(queued.Job.JobId, token);

        Assert.Equal(AnalysisJobReadStatus.Found, found.Status);
        Assert.Equal(AnalysisJobState.Queued, found.Snapshot?.Job.State);
        Assert.Equal(AnalysisJobReadStatus.Found, queuedFound.Status);

        AnalysisClaimNextResult claimed = await store.ClaimNextAsync(
            environment.CreateClaimRequest(
                environment.Clock.GetUtcNow(),
                TimeSpan.FromMinutes(2)),
            token);
        Assert.Equal(AnalysisClaimNextStatus.Claimed, claimed.Status);

        AnalysisJobReadResult claimedFound =
            await store.FindAsync(queued.Job.JobId, token);
        AnalysisJobReadResult claimedQueued =
            await store.FindQueuedAsync(queued.Job.JobId, token);
        Assert.Equal(AnalysisJobReadStatus.Found, claimedFound.Status);
        Assert.Equal(AnalysisJobState.Claimed, claimedFound.Snapshot?.Job.State);
        Assert.Equal(AnalysisJobReadStatus.NotFound, claimedQueued.Status);

        AnalysisJobReadResult missing =
            await store.FindAsync(Guid.NewGuid(), token);
        Assert.Equal(AnalysisJobReadStatus.NotFound, missing.Status);

        EfAnalysisJobStore otherSpaceStore = new(
            new SpaceId(Guid.NewGuid()),
            new CapturingDiagnosticSink(),
            environment.CreateGate(),
            new AllowControlAuthorityGate(),
            environment.Clock);
        AnalysisJobReadResult crossSpace =
            await otherSpaceStore.FindAsync(queued.Job.JobId, token);
        Assert.Equal(AnalysisJobReadStatus.Unknown, crossSpace.Status);

        await environment.CorruptSnapshotAsync(queued.Job.JobId, token);
        AnalysisJobReadResult corrupt =
            await store.FindAsync(queued.Job.JobId, token);
        Assert.Equal(AnalysisJobReadStatus.Unknown, corrupt.Status);
        Assert.Null(corrupt.Snapshot);
    }

    [Fact]
    public async Task AcceptRequest_replays_immutable_history_and_conflicts_on_effect_change()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(token);
        EfAnalysisJobStore store = environment.CreateStore();
        AnalysisAuthorizedJobRequest request =
            environment.CreateAuthorizedRequest();

        AnalysisJobRequestResult created =
            await store.AcceptRequestAsync(request, token);
        AnalysisJobRequestResult replayed =
            await store.AcceptRequestAsync(request, token);

        Assert.Equal(AnalysisJobRequestStatus.Created, created.Status);
        Assert.Equal(AnalysisJobRequestStatus.Idempotent, replayed.Status);
        AnalysisJobSnapshot queued =
            Assert.IsType<AnalysisJobSnapshot>(created.Snapshot);
        AnalysisJobSnapshot replayedQueued =
            Assert.IsType<AnalysisJobSnapshot>(replayed.Snapshot);
        Assert.Equal(queued.Job.JobId, replayedQueued.Job.JobId);
        Assert.Equal(AnalysisJobState.Queued, replayedQueued.Job.State);
        Assert.Equal(0, replayedQueued.Job.Revision);

        AnalysisClaimNextResult claimed = await store.ClaimNextAsync(
            environment.CreateClaimRequest(
                environment.Clock.GetUtcNow(),
                TimeSpan.FromMinutes(2)),
            token);
        Assert.Equal(AnalysisClaimNextStatus.Claimed, claimed.Status);

        AnalysisJobRequestResult replayAfterStateChange =
            await store.AcceptRequestAsync(request, token);
        AnalysisJobSnapshot historical =
            Assert.IsType<AnalysisJobSnapshot>(replayAfterStateChange.Snapshot);
        Assert.Equal(
            AnalysisJobRequestStatus.Idempotent,
            replayAfterStateChange.Status);
        Assert.Equal(queued.Job.JobId, historical.Job.JobId);
        Assert.Equal(AnalysisJobState.Queued, historical.Job.State);
        Assert.Equal(0, historical.Job.Revision);

        var changedGeneration = new AnalysisGrantSourceGeneration(
            environment.SpaceId.Value,
            environment.Generation.SourceRevision + 1,
            environment.Generation.RestoreGeneration,
            environment.Generation.RevocationGeneration);
        var changedEffect = new AnalysisAuthorizedJobRequest(
            request.Request,
            request.Authorization,
            changedGeneration);
        AnalysisJobRequestResult conflict =
            await store.AcceptRequestAsync(changedEffect, token);

        Assert.Equal(AnalysisJobRequestStatus.BindingConflict, conflict.Status);
        Assert.Equal(
            AnalysisPersistenceCode.BindingConflict,
            conflict.ReasonCode);
        Assert.Null(conflict.Snapshot);
    }

    [Fact]
    public async Task Claim_and_renew_use_real_cas_claim_and_lease_checks()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(token);
        EfAnalysisJobStore store = environment.CreateStore();
        AnalysisJobRequestResult accepted = await store.AcceptRequestAsync(
            environment.CreateAuthorizedRequest(),
            token);
        AnalysisJobSnapshot queued =
            Assert.IsType<AnalysisJobSnapshot>(accepted.Snapshot);
        DateTimeOffset claimedAt = environment.Clock.GetUtcNow();
        Guid ownerId = Guid.NewGuid();
        Guid ownershipToken = Guid.NewGuid();
        AnalysisClaimNextRequest claimRequest =
            environment.CreateClaimRequest(
                claimedAt,
                TimeSpan.FromSeconds(90),
                ownerId,
                ownershipToken);

        AnalysisClaimNextResult claimed =
            await store.ClaimNextAsync(claimRequest, token);
        AnalysisClaimNextResult claimReplay =
            await store.ClaimNextAsync(claimRequest, token);

        Assert.Equal(AnalysisClaimNextStatus.Claimed, claimed.Status);
        Assert.Equal(AnalysisClaimNextStatus.ClaimReplayed, claimReplay.Status);
        AnalysisJobSnapshot afterClaim =
            Assert.IsType<AnalysisJobSnapshot>(claimed.Snapshot);
        Assert.Equal(queued.Job.JobId, afterClaim.Job.JobId);
        Assert.Equal(AnalysisJobState.Claimed, afterClaim.Job.State);
        Assert.Equal(1, afterClaim.Job.Revision);

        environment.Clock.Set(claimedAt.AddSeconds(1));
        AnalysisClaimNextResult secondClaim = await store.ClaimNextAsync(
            environment.CreateClaimRequest(
                claimedAt.AddSeconds(1),
                TimeSpan.FromSeconds(90),
                Guid.NewGuid(),
                Guid.NewGuid()),
            token);
        Assert.Equal(
            AnalysisClaimNextStatus.NoEligibleQueuedJob,
            secondClaim.Status);

        DateTimeOffset renewedAt = claimedAt.AddSeconds(30);
        environment.Clock.Set(renewedAt);
        var renewal = new AnalysisLeaseRenewalRequest(
            Guid.NewGuid(),
            queued.Job.JobId,
            1,
            ownerId,
            ownershipToken,
            renewedAt,
            claimedAt.AddSeconds(150),
            environment.Authorization,
            environment.Generation);

        AnalysisLeaseRenewalResult renewed =
            await store.RenewClaimAsync(renewal, token);
        AnalysisLeaseRenewalResult renewalReplay =
            await store.RenewClaimAsync(renewal, token);

        Assert.Equal(AnalysisLeaseRenewalStatus.Renewed, renewed.Status);
        Assert.Equal(AnalysisLeaseRenewalStatus.Replayed, renewalReplay.Status);
        AnalysisJobSnapshot afterRenew =
            Assert.IsType<AnalysisJobSnapshot>(renewed.Snapshot);
        Assert.Equal(2, afterRenew.Job.Revision);
        Assert.Equal(
            claimedAt.AddSeconds(150),
            afterRenew.Job.Claim?.ExpiresAtUtc);

        environment.Clock.Set(claimedAt.AddSeconds(40));
        var wrongToken = new AnalysisLeaseRenewalRequest(
            Guid.NewGuid(),
            queued.Job.JobId,
            2,
            ownerId,
            Guid.NewGuid(),
            claimedAt.AddSeconds(40),
            claimedAt.AddSeconds(160),
            environment.Authorization,
            environment.Generation);
        AnalysisLeaseRenewalResult mismatch =
            await store.RenewClaimAsync(wrongToken, token);
        AnalysisJobReadResult unchangedAfterMismatch =
            await store.FindAsync(queued.Job.JobId, token);

        Assert.Equal(AnalysisLeaseRenewalStatus.ClaimMismatch, mismatch.Status);
        Assert.Equal(
            AnalysisPersistenceCode.ClaimMismatch,
            mismatch.ReasonCode);
        Assert.Equal(
            2,
            unchangedAfterMismatch.Snapshot?.Job.Revision);

        environment.Clock.Set(claimedAt.AddSeconds(151));
        var expired = new AnalysisLeaseRenewalRequest(
            Guid.NewGuid(),
            queued.Job.JobId,
            2,
            ownerId,
            ownershipToken,
            claimedAt.AddSeconds(151),
            claimedAt.AddSeconds(210),
            environment.Authorization,
            environment.Generation);
        AnalysisLeaseRenewalResult leaseExpired =
            await store.RenewClaimAsync(expired, token);
        AnalysisJobReadResult unchangedAfterExpiry =
            await store.FindAsync(queued.Job.JobId, token);

        Assert.Equal(AnalysisLeaseRenewalStatus.LeaseExpired, leaseExpired.Status);
        Assert.Equal(AnalysisPersistenceCode.LeaseExpired, leaseExpired.ReasonCode);
        Assert.Equal(2, unchangedAfterExpiry.Snapshot?.Job.Revision);
    }

    [Fact]
    public async Task Start_resume_and_control_write_real_transitions_but_revocation_does_not_block_stop()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(token);
        var controlGate = new AllowControlAuthorityGate();
        EfAnalysisJobStore store = environment.CreateStore(controlGate);
        AnalysisJobRequestResult accepted = await store.AcceptRequestAsync(
            environment.CreateAuthorizedRequest(),
            token);
        Guid jobId =
            Assert.IsType<AnalysisJobSnapshot>(accepted.Snapshot).Job.JobId;
        DateTimeOffset baseTime = environment.Clock.GetUtcNow();
        AnalysisClaimNextResult firstClaim = await store.ClaimNextAsync(
            environment.CreateClaimRequest(
                baseTime,
                TimeSpan.FromMinutes(4)),
            token);
        AnalysisJobSnapshot firstClaimed =
            Assert.IsType<AnalysisJobSnapshot>(firstClaim.Snapshot);

        DateTimeOffset firstStartAt = baseTime.AddSeconds(10);
        environment.Clock.Set(firstStartAt);
        Guid firstStartId = Guid.NewGuid();
        AnalysisStartRequest firstStart =
            environment.CreateStartRequest(
                firstClaimed,
                firstStartId,
                firstStartAt);
        AnalysisJobTransitionResult started =
            await store.StartAsync(firstStart, token);
        AnalysisJobTransitionResult startReplay =
            await store.StartAsync(firstStart, token);

        Assert.Equal(AnalysisJobTransitionStatus.Applied, started.Status);
        Assert.Equal(AnalysisJobTransitionStatus.Replayed, startReplay.Status);
        AnalysisJobSnapshot running =
            Assert.IsType<AnalysisJobSnapshot>(started.Snapshot);
        Assert.Equal(AnalysisJobState.Running, running.Job.State);
        Assert.Equal(2, running.Job.Revision);

        AnalysisStartRequest changedStart =
            environment.CreateStartRequest(
                firstClaimed,
                firstStartId,
                firstStartAt.AddSeconds(1),
                reasonCode: "changed.start");
        AnalysisJobTransitionResult duplicateStart =
            await store.StartAsync(changedStart, token);
        Assert.Equal(
            AnalysisJobTransitionStatus.DuplicateConflict,
            duplicateStart.Status);
        Assert.Equal(
            AnalysisPersistenceCode.DuplicateConflict,
            duplicateStart.ReasonCode);

        DateTimeOffset firstInterruptAt = baseTime.AddSeconds(20);
        environment.Clock.Set(firstInterruptAt);
        AnalysisJobControlRequest firstInterrupt =
            environment.CreateControlRequest(
                running,
                AnalysisJobTransitionKind.Interrupt,
                firstInterruptAt,
                "fixture.interrupt");
        AnalysisJobTransitionResult interrupted =
            await store.ApplyControlTransitionAsync(firstInterrupt, token);
        AnalysisJobSnapshot firstInterrupted =
            Assert.IsType<AnalysisJobSnapshot>(interrupted.Snapshot);
        Assert.Equal(AnalysisJobTransitionStatus.Applied, interrupted.Status);
        Assert.Equal(AnalysisJobState.Interrupted, firstInterrupted.Job.State);
        Assert.Equal(3, firstInterrupted.Job.Revision);

        AnalysisInterruptedJobsResult interruptedRead =
            await store.ReadInterruptedAsync(environment.SpaceId.Value, token);
        Assert.Equal(AnalysisJobReadStatus.Found, interruptedRead.Status);
        Assert.Contains(
            interruptedRead.Jobs,
            value => value.Job.JobId == jobId
                && value.Job.State == AnalysisJobState.Interrupted);

        DateTimeOffset resumeAt = baseTime.AddSeconds(30);
        environment.Clock.Set(resumeAt);
        var resume = new AnalysisResumeRequest(
            new AnalysisJobTransition(
                Guid.NewGuid(),
                jobId,
                firstInterrupted.Job.Revision,
                AnalysisJobTransitionKind.Resume,
                resumeAt),
            environment.Authorization,
            environment.Generation);
        AnalysisJobTransitionResult resumed =
            await store.ResumeInterruptedAsync(resume, token);
        AnalysisJobTransitionResult resumeReplay =
            await store.ResumeInterruptedAsync(resume, token);
        AnalysisJobSnapshot resumedSnapshot =
            Assert.IsType<AnalysisJobSnapshot>(resumed.Snapshot);

        Assert.Equal(AnalysisJobTransitionStatus.Applied, resumed.Status);
        Assert.Equal(AnalysisJobTransitionStatus.Replayed, resumeReplay.Status);
        Assert.Equal(AnalysisJobState.Queued, resumedSnapshot.Job.State);
        Assert.Equal(2, resumedSnapshot.Job.Attempt);
        Assert.Equal(4, resumedSnapshot.Job.Revision);

        DateTimeOffset secondClaimAt = baseTime.AddSeconds(40);
        environment.Clock.Set(secondClaimAt);
        AnalysisClaimNextResult secondClaim = await store.ClaimNextAsync(
            environment.CreateClaimRequest(
                secondClaimAt,
                TimeSpan.FromMinutes(3)),
            token);
        AnalysisJobSnapshot secondClaimed =
            Assert.IsType<AnalysisJobSnapshot>(secondClaim.Snapshot);
        DateTimeOffset secondStartAt = baseTime.AddSeconds(50);
        environment.Clock.Set(secondStartAt);
        AnalysisJobTransitionResult secondStarted = await store.StartAsync(
            environment.CreateStartRequest(
                secondClaimed,
                Guid.NewGuid(),
                secondStartAt),
            token);
        AnalysisJobSnapshot secondRunning =
            Assert.IsType<AnalysisJobSnapshot>(secondStarted.Snapshot);
        Assert.Equal(AnalysisJobState.Running, secondRunning.Job.State);
        Assert.Equal(6, secondRunning.Job.Revision);

        DateTimeOffset revokedAt = baseTime.AddSeconds(60);
        environment.Clock.Set(revokedAt);
        await environment.AdvanceRevocationGenerationAsync(token);
        environment.Clock.Set(baseTime.AddSeconds(70));
        AnalysisLeaseRenewalRequest revokedRenewal = environment
            .CreateRenewalRequest(
                secondRunning,
                baseTime.AddSeconds(70),
                baseTime.AddSeconds(130));
        AnalysisLeaseRenewalResult revoked =
            await store.RenewClaimAsync(revokedRenewal, token);
        Assert.Equal(AnalysisLeaseRenewalStatus.Unauthorized, revoked.Status);
        Assert.Equal(
            "analysis.job.source_generation_changed",
            revoked.ReasonCode);

        DateTimeOffset secondInterruptAt = baseTime.AddSeconds(80);
        environment.Clock.Set(secondInterruptAt);
        AnalysisJobControlRequest secondInterrupt =
            environment.CreateControlRequest(
                secondRunning,
                AnalysisJobTransitionKind.Interrupt,
                secondInterruptAt,
                "fixture.revoked.interrupt");
        AnalysisJobTransitionResult secondInterrupted =
            await store.ApplyControlTransitionAsync(secondInterrupt, token);
        AnalysisJobSnapshot interruptedAfterRevocation =
            Assert.IsType<AnalysisJobSnapshot>(secondInterrupted.Snapshot);
        Assert.Equal(AnalysisJobTransitionStatus.Applied, secondInterrupted.Status);
        Assert.Equal(
            AnalysisJobState.Interrupted,
            interruptedAfterRevocation.Job.State);
        Assert.Equal(7, interruptedAfterRevocation.Job.Revision);

        AnalysisInterruptedJobsResult revokedInterruptedRead =
            await store.ReadInterruptedAsync(environment.SpaceId.Value, token);
        Assert.Equal(AnalysisJobReadStatus.Found, revokedInterruptedRead.Status);
        Assert.Contains(
            revokedInterruptedRead.Jobs,
            value => value.Job.JobId == jobId);

        DateTimeOffset cancelAt = baseTime.AddSeconds(90);
        environment.Clock.Set(cancelAt);
        AnalysisJobControlRequest cancel =
            environment.CreateControlRequest(
                interruptedAfterRevocation,
                AnalysisJobTransitionKind.CancelInterrupted,
                cancelAt,
                "fixture.cancel");
        AnalysisJobTransitionResult cancelled =
            await store.ApplyControlTransitionAsync(cancel, token);
        AnalysisJobTransitionResult cancelledReplay =
            await store.ApplyControlTransitionAsync(cancel, token);
        AnalysisJobTransitionResult interruptReplay =
            await store.ApplyControlTransitionAsync(secondInterrupt, token);

        Assert.Equal(AnalysisJobTransitionStatus.Applied, cancelled.Status);
        Assert.Equal(AnalysisJobTransitionStatus.Replayed, cancelledReplay.Status);
        Assert.Equal(
            AnalysisJobTransitionStatus.Replayed,
            interruptReplay.Status);
        Assert.Equal(
            AnalysisJobState.Interrupted,
            interruptReplay.Snapshot?.Job.State);
        Assert.Equal(
            AnalysisJobState.Cancelled,
            cancelled.Snapshot?.Job.State);
        Assert.Equal(8, cancelled.Snapshot?.Job.Revision);
    }

    [Fact]
    public async Task Persistence_constraints_and_unknown_reads_fail_closed_atomically()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(token);
        var controlGate = new AllowControlAuthorityGate();
        EfAnalysisJobStore store = environment.CreateStore(controlGate);
        AnalysisJobRequestResult accepted = await store.AcceptRequestAsync(
            environment.CreateAuthorizedRequest(),
            token);
        Guid jobId =
            Assert.IsType<AnalysisJobSnapshot>(accepted.Snapshot).Job.JobId;
        AnalysisClaimNextRequest claimRequest =
            environment.CreateClaimRequest(
                environment.Clock.GetUtcNow(),
                TimeSpan.FromMinutes(3));
        AnalysisClaimNextResult claimed =
            await store.ClaimNextAsync(claimRequest, token);
        AnalysisJobSnapshot claimedSnapshot =
            Assert.IsType<AnalysisJobSnapshot>(claimed.Snapshot);

        await using (MediaDesktopDbContext context =
            await environment.Database
                .CreateContextFactory()
                .CreateDbContextAsync(token))
        {
            Assert.Equal(
                1,
                await context.AnalysisJobs.CountAsync(token));
            Assert.Equal(
                1,
                await context.AnalysisJobTransitions.CountAsync(token));
            Assert.Equal(
                1,
                await context.AnalysisJobAcknowledgements.CountAsync(
                    row => row.OperationId
                        == claimRequest.ClaimTransitionId,
                    token));
            Assert.Equal(
                2,
                await context.AnalysisJobAcknowledgements.CountAsync(token));
        }

        await AssertJobSaveFailsAsync(
            environment,
            async (context, testToken) =>
            {
                AnalysisJobPersistenceRow duplicate = await context
                    .AnalysisJobs
                    .AsNoTracking()
                    .SingleAsync(row => row.JobId == jobId, testToken);
                duplicate.JobId = Guid.NewGuid();
                context.AnalysisJobs.Add(duplicate);
            },
            token);

        await AssertJobSaveFailsAsync(
            environment,
            async (context, testToken) =>
            {
                AnalysisJobTransitionPersistenceRow duplicate = await context
                    .AnalysisJobTransitions
                    .AsNoTracking()
                    .SingleAsync(row => row.JobId == jobId, testToken);
                duplicate.TransitionId = Guid.NewGuid();
                context.AnalysisJobTransitions.Add(duplicate);
            },
            token);

        await AssertJobSaveFailsAsync(
            environment,
            async (context, testToken) =>
            {
                AnalysisJobPersistenceRow partialClaim = await context
                    .AnalysisJobs
                    .AsNoTracking()
                    .SingleAsync(row => row.JobId == jobId, testToken);
                partialClaim.ClaimOwnerId = null;
                context.AnalysisJobs.Update(partialClaim);
            },
            token);

        await AssertJobSaveFailsAsync(
            environment,
            async (context, testToken) =>
            {
                AnalysisJobPersistenceRow completedWithoutArtifact =
                    await context
                        .AnalysisJobs
                        .AsNoTracking()
                        .SingleAsync(row => row.JobId == jobId, testToken);
                completedWithoutArtifact.JobState =
                    AnalysisJobState.Completed;
                completedWithoutArtifact.SelectedArtifactId = null;
                context.AnalysisJobs.Update(completedWithoutArtifact);
            },
            token);

        await using (MediaDesktopDbContext corruptAckContext =
            await environment.Database
                .CreateContextFactory()
                .CreateDbContextAsync(token))
        {
            AnalysisJobAcknowledgementPersistenceRow acknowledgement =
                await corruptAckContext
                    .AnalysisJobAcknowledgements
                    .SingleAsync(
                        row => row.OperationId
                            == claimRequest.ClaimTransitionId,
                        token);
            acknowledgement.OperationFamily =
                AnalysisJobOperationFamily.Transition;
            Assert.Equal(
                1,
                await corruptAckContext.SaveChangesAsync(token));
        }

        AnalysisClaimNextResult corruptReplay =
            await store.ClaimNextAsync(claimRequest, token);
        AnalysisJobReadResult unchanged =
            await store.FindAsync(jobId, token);
        Assert.Equal(AnalysisClaimNextStatus.Unknown, corruptReplay.Status);
        Assert.Null(corruptReplay.Snapshot);
        Assert.Equal(1, unchanged.Snapshot?.Job.Revision);

        DateTimeOffset interruptAt = environment.Clock.GetUtcNow();
        AnalysisJobControlRequest interrupt =
            environment.CreateControlRequest(
                claimedSnapshot,
                AnalysisJobTransitionKind.Interrupt,
                interruptAt,
                "fixture.constraints.interrupt");
        AnalysisJobTransitionResult interrupted =
            await store.ApplyControlTransitionAsync(interrupt, token);
        Assert.Equal(AnalysisJobTransitionStatus.Applied, interrupted.Status);

        await environment.CorruptSnapshotAsync(jobId, token);
        AnalysisInterruptedJobsResult interruptedRead =
            await store.ReadInterruptedAsync(environment.SpaceId.Value, token);
        Assert.Equal(AnalysisJobReadStatus.Unknown, interruptedRead.Status);
        Assert.Empty(interruptedRead.Jobs);
    }

    [Fact]
    public async Task Control_without_gate_rejects_future_and_missing_jobs_without_ack()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(token);
        var sinkFailure =
            new InvalidOperationException("test.diagnostic_sink_failure");
        EfAnalysisJobStore store = environment.CreateStore(
            diagnosticSink: new ThrowingDiagnosticSink(sinkFailure));
        AnalysisJobSnapshot queued = Assert.IsType<AnalysisJobSnapshot>(
            (await store.AcceptRequestAsync(
                environment.CreateAuthorizedRequest(),
                token)).Snapshot);
        DateTimeOffset now = environment.Clock.GetUtcNow();

        AnalysisJobControlRequest future =
            environment.CreateControlRequest(
                queued.Job.JobId,
                queued.Job.Revision,
                null,
                AnalysisJobTransitionKind.CancelQueued,
                now.AddMinutes(1),
                "fixture.future");
        AnalysisJobControlRequest missing =
            environment.CreateControlRequest(
                Guid.NewGuid(),
                0,
                null,
                AnalysisJobTransitionKind.CancelQueued,
                now,
                "fixture.missing");

        AnalysisJobTransitionResult futureResult =
            await store.ApplyControlTransitionAsync(future, token);
        AnalysisJobTransitionResult missingResult =
            await store.ApplyControlTransitionAsync(missing, token);

        Assert.Equal(AnalysisJobTransitionStatus.Unknown, futureResult.Status);
        Assert.Equal(
            MissingAnalysisJobControlAuthorityGate.UnavailableReason,
            futureResult.ReasonCode);
        Assert.Equal(AnalysisJobTransitionStatus.Unknown, missingResult.Status);
        Assert.Equal(
            MissingAnalysisJobControlAuthorityGate.UnavailableReason,
            missingResult.ReasonCode);
        Assert.Null(futureResult.Snapshot);
        Assert.Null(missingResult.Snapshot);
        Assert.Same(
            sinkFailure,
            store.LastDiagnosticDeliveryFailure?.Cause);
        Assert.Equal(
            MissingAnalysisJobControlAuthorityGate.UnavailableReason,
            store.LastDiagnosticDeliveryFailure?.Diagnostic.ReasonCode);

        AnalysisJobReadResult unchanged =
            await store.FindAsync(queued.Job.JobId, token);
        Assert.Equal(AnalysisJobState.Queued, unchanged.Snapshot?.Job.State);
        Assert.Equal(0, unchanged.Snapshot?.Job.Revision);

        await using MediaDesktopDbContext context =
            await environment.Database
                .CreateContextFactory()
                .CreateDbContextAsync(token);
        Guid[] operationIds =
        [
            future.Transition.TransitionId,
            missing.Transition.TransitionId
        ];
        Assert.False(
            await context.AnalysisJobAcknowledgements.AnyAsync(
                row => operationIds.Contains(row.OperationId),
                token));
        Assert.Equal(0, await context.AnalysisJobTransitions.CountAsync(token));
        Assert.Equal(1, await context.AnalysisJobs.CountAsync(token));
    }

    [Fact]
    public async Task Cross_space_rows_are_rejected_inside_the_authorized_query()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(token);
        AnalysisJobSnapshot queued = Assert.IsType<AnalysisJobSnapshot>(
            (await environment.CreateStore().AcceptRequestAsync(
                environment.CreateAuthorizedRequest(),
                token)).Snapshot);
        await using (MediaDesktopDbContext context =
            await environment.Database
                .CreateContextFactory()
                .CreateDbContextAsync(token))
        {
            AnalysisJobPersistenceRow row = await context
                .AnalysisJobs
                .SingleAsync(
                    value => value.JobId == queued.Job.JobId,
                    token);
            Guid foreignSpaceId = Guid.NewGuid();
            row.IntentSpaceId = foreignSpaceId;
            row.AuthorizationSpaceId = foreignSpaceId;
            Assert.Equal(1, await context.SaveChangesAsync(token));
        }

        TestSpaceGate queryGate = environment.CreateGate();
        EfAnalysisJobStore store = environment.CreateStore(
            spaceGate: queryGate);
        AnalysisJobReadResult result =
            await store.FindAsync(queued.Job.JobId, token);

        Assert.Equal(AnalysisJobReadStatus.Unknown, result.Status);
        Assert.Equal("analysis.job.cross_space", result.ReasonCode);
        Assert.Equal(1, queryGate.Acquisitions);
    }

    [Fact]
    public async Task Coalesce_filters_history_before_limit_and_rejects_grant_switch()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(token);
        var controlGate = new AllowControlAuthorityGate();
        EfAnalysisJobStore store = environment.CreateStore(controlGate);
        DateTimeOffset baseTime = environment.Clock.GetUtcNow();

        for (int index = 0; index < 32; index++)
        {
            DateTimeOffset requestAt = baseTime.AddSeconds(index);
            environment.Clock.Set(requestAt);
            AnalysisJobSnapshot terminal = Assert.IsType<AnalysisJobSnapshot>(
                (await store.AcceptRequestAsync(
                    environment.CreateAuthorizedRequest(
                        mode: AnalysisRequestMode.CoalesceActive,
                        requestedAtUtc: requestAt),
                    token)).Snapshot);
            AnalysisJobTransitionResult cancelled =
                await store.ApplyControlTransitionAsync(
                    environment.CreateControlRequest(
                        terminal,
                        AnalysisJobTransitionKind.CancelQueued,
                        requestAt,
                        $"fixture.terminal.{index}"),
                    token);
            Assert.Equal(
                AnalysisJobTransitionStatus.Applied,
                cancelled.Status);
        }

        DateTimeOffset activeAt = baseTime.AddSeconds(32);
        environment.Clock.Set(activeAt);
        Guid candidateOneId = Guid.NewGuid();
        Guid candidateTwoId;
        do
        {
            candidateTwoId = Guid.NewGuid();
        }
        while (string.Equals(
            candidateOneId.ToString("D").ToUpperInvariant(),
            candidateTwoId.ToString("D").ToUpperInvariant(),
            StringComparison.Ordinal));
        bool firstSortsEarlier = string.CompareOrdinal(
            candidateOneId.ToString("D").ToUpperInvariant(),
            candidateTwoId.ToString("D").ToUpperInvariant()) < 0;
        Guid expectedActiveJobId =
            firstSortsEarlier ? candidateOneId : candidateTwoId;
        Guid insertedFirstJobId =
            firstSortsEarlier ? candidateTwoId : candidateOneId;
        AnalysisAuthorizedJobRequest firstCandidate =
            environment.CreateAuthorizedRequest(
                mode: AnalysisRequestMode.CoalesceActive,
                requestedAtUtc: activeAt);
        AnalysisAuthorizedJobRequest secondCandidate =
            environment.CreateAuthorizedRequest(
                mode: AnalysisRequestMode.CoalesceActive,
                requestedAtUtc: activeAt);
        // Public Accept would coalesce this row away. Seed two valid active
        // snapshots in insertion order opposite to their job-id order.
        var insertedFirstSnapshot = new AnalysisJobSnapshot(
            firstCandidate.Request,
            AnalysisJob.CreateQueued(
                insertedFirstJobId,
                firstCandidate.Request.Intent,
                activeAt),
            firstCandidate.Binding,
            firstCandidate.EffectFingerprint);
        var expectedActiveSnapshot = new AnalysisJobSnapshot(
            secondCandidate.Request,
            AnalysisJob.CreateQueued(
                expectedActiveJobId,
                secondCandidate.Request.Intent,
                activeAt),
            secondCandidate.Binding,
            secondCandidate.EffectFingerprint);
        await using (MediaDesktopDbContext context =
            await environment.Database
                .CreateContextFactory()
                .CreateDbContextAsync(token))
        {
            context.AnalysisJobs.Add(
                AnalysisJobPersistenceRowCodec.Encode(
                    insertedFirstSnapshot));
            Assert.Equal(1, await context.SaveChangesAsync(token));
            context.AnalysisJobs.Add(
                AnalysisJobPersistenceRowCodec.Encode(
                    expectedActiveSnapshot));
            Assert.Equal(1, await context.SaveChangesAsync(token));
        }

        DateTimeOffset coalesceAt = baseTime.AddSeconds(33);
        environment.Clock.Set(coalesceAt);
        AnalysisJobRequestResult orderedCoalesce =
            await store.AcceptRequestAsync(
                environment.CreateAuthorizedRequest(
                    mode: AnalysisRequestMode.CoalesceActive,
                    requestedAtUtc: coalesceAt),
                token);
        AnalysisJobSnapshot coalescedSnapshot =
            Assert.IsType<AnalysisJobSnapshot>(orderedCoalesce.Snapshot);
        Assert.Equal(
            AnalysisJobRequestStatus.Coalesced,
            orderedCoalesce.Status);
        Assert.Equal(
            expectedActiveJobId,
            coalescedSnapshot.Job.JobId);

        AnalysisGrantValidationRequest otherAuthorization =
            await environment.CreateAdditionalAuthorizationAsync(token);
        DateTimeOffset otherRequestAt = baseTime.AddSeconds(36);
        environment.Clock.Set(otherRequestAt);
        AnalysisAuthorizedJobRequest otherGrant =
            environment.CreateAuthorizedRequest(
                authorization: otherAuthorization,
                mode: AnalysisRequestMode.CoalesceActive,
                requestedAtUtc: otherRequestAt);
        AnalysisJobRequestResult otherGrantResult =
            await store.AcceptRequestAsync(otherGrant, token);
        AnalysisJobSnapshot otherGrantJob =
            Assert.IsType<AnalysisJobSnapshot>(otherGrantResult.Snapshot);
        Assert.Equal(AnalysisJobRequestStatus.Created, otherGrantResult.Status);
        Assert.NotEqual(expectedActiveJobId, otherGrantJob.Job.JobId);

        var switchedAuthorization = new AnalysisAuthorizedJobRequest(
            otherGrant.Request,
            environment.Authorization,
            environment.Generation);
        AnalysisJobRequestResult switched =
            await store.AcceptRequestAsync(switchedAuthorization, token);
        Assert.Equal(AnalysisJobRequestStatus.BindingConflict, switched.Status);
        Assert.Equal(
            AnalysisPersistenceCode.BindingConflict,
            switched.ReasonCode);
        Assert.Null(switched.Snapshot);
    }

    [Fact]
    public async Task Start_rechecks_the_grant_window_at_the_cas_boundary()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(token);
        EfAnalysisJobStore store = environment.CreateStore();
        AnalysisJobSnapshot queued = Assert.IsType<AnalysisJobSnapshot>(
            (await store.AcceptRequestAsync(
                environment.CreateAuthorizedRequest(),
                token)).Snapshot);
        DateTimeOffset baseTime = environment.Clock.GetUtcNow();
        AnalysisJobSnapshot claimed = Assert.IsType<AnalysisJobSnapshot>(
            (await store.ClaimNextAsync(
                environment.CreateClaimRequest(
                    baseTime,
                    TimeSpan.FromMinutes(4)),
                token)).Snapshot);
        DateTimeOffset transitionAt = baseTime.AddSeconds(1);
        environment.Clock.Set(transitionAt);
        AnalysisStartRequest start =
            environment.CreateStartRequest(
                claimed,
                Guid.NewGuid(),
                transitionAt);
        environment.Clock.Script(
            transitionAt,
            transitionAt,
            transitionAt,
            environment.Grant.ExpiresAtUtc);

        AnalysisJobTransitionResult crossed =
            await store.StartAsync(start, token);

        Assert.Equal(AnalysisJobTransitionStatus.Unauthorized, crossed.Status);
        Assert.Equal("analysis.grant.expired", crossed.ReasonCode);
        Assert.Null(crossed.Snapshot);
        AnalysisJobReadResult unchanged =
            await store.FindAsync(queued.Job.JobId, token);
        Assert.Equal(AnalysisJobState.Claimed, unchanged.Snapshot?.Job.State);
        Assert.Equal(1, unchanged.Snapshot?.Job.Revision);
    }

    [Fact]
    public async Task Awaiting_control_authority_rechecks_the_claim_lease()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(token);
        AnalysisJobSnapshot queued = Assert.IsType<AnalysisJobSnapshot>(
            (await environment.CreateStore().AcceptRequestAsync(
                environment.CreateAuthorizedRequest(),
                token)).Snapshot);
        DateTimeOffset baseTime = environment.Clock.GetUtcNow();
        AnalysisJobSnapshot claimed = Assert.IsType<AnalysisJobSnapshot>(
            (await environment.CreateStore().ClaimNextAsync(
                environment.CreateClaimRequest(
                    baseTime,
                    TimeSpan.FromMinutes(2)),
                token)).Snapshot);
        DateTimeOffset startAt = baseTime.AddSeconds(1);
        environment.Clock.Set(startAt);
        AnalysisJobSnapshot running = Assert.IsType<AnalysisJobSnapshot>(
            (await environment.CreateStore().StartAsync(
                environment.CreateStartRequest(
                    claimed,
                    Guid.NewGuid(),
                    startAt),
                token)).Snapshot);
        DateTimeOffset leaseExpiry =
            Assert.IsType<AnalysisJobClaim>(running.Job.Claim).ExpiresAtUtc;
        var gateEntered = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var advancingGate = new AllowControlAuthorityGate(
            async () =>
            {
                gateEntered.TrySetResult(true);
                await Task.Yield();
                environment.Clock.Set(leaseExpiry);
            });
        EfAnalysisJobStore controlStore =
            environment.CreateStore(advancingGate);
        DateTimeOffset interruptAt = baseTime.AddSeconds(2);
        environment.Clock.Set(interruptAt);
        AnalysisJobControlRequest interrupt =
            environment.CreateControlRequest(
                running,
                AnalysisJobTransitionKind.Interrupt,
                interruptAt,
                "fixture.lease_crossing");

        AnalysisJobTransitionResult result =
            await controlStore.ApplyControlTransitionAsync(interrupt, token);

        Assert.True(await gateEntered.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token));
        Assert.Equal(1, advancingGate.Entries);
        Assert.Equal(AnalysisJobTransitionStatus.ClaimMismatch, result.Status);
        Assert.Equal(AnalysisPersistenceCode.LeaseExpired, result.ReasonCode);
        Assert.Null(result.Snapshot);
        AnalysisJobReadResult unchanged =
            await controlStore.FindAsync(queued.Job.JobId, token);
        Assert.Equal(AnalysisJobState.Running, unchanged.Snapshot?.Job.State);
        Assert.Equal(2, unchanged.Snapshot?.Job.Revision);
    }

    [Fact]
    public async Task Concurrent_start_requests_apply_at_most_one_revision()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(token);
        EfAnalysisJobStore store = environment.CreateStore();
        AnalysisJobSnapshot queued = Assert.IsType<AnalysisJobSnapshot>(
            (await store.AcceptRequestAsync(
                environment.CreateAuthorizedRequest(),
                token)).Snapshot);
        DateTimeOffset baseTime = environment.Clock.GetUtcNow();
        AnalysisJobSnapshot claimed = Assert.IsType<AnalysisJobSnapshot>(
            (await store.ClaimNextAsync(
                environment.CreateClaimRequest(
                    baseTime,
                    TimeSpan.FromMinutes(4)),
                token)).Snapshot);
        DateTimeOffset transitionAt = baseTime.AddSeconds(1);
        environment.Clock.Set(transitionAt);
        Guid firstTransitionId = Guid.NewGuid();
        Guid secondTransitionId = Guid.NewGuid();
        AnalysisStartRequest first =
            environment.CreateStartRequest(
                claimed,
                firstTransitionId,
                transitionAt);
        AnalysisStartRequest second =
            environment.CreateStartRequest(
                claimed,
                secondTransitionId,
                transitionAt);

        // Both stores have entered space acquisition before either can begin
        // its transaction; SQLite determines the serialized winner afterward.
        using var rendezvous = new Barrier(2);
        int successfulRendezvous = 0;
        void JoinRendezvous()
        {
            if (!rendezvous.SignalAndWait(TimeSpan.FromSeconds(10)))
            {
                throw new TimeoutException("test.clock_rendezvous_timeout");
            }
            Interlocked.Increment(ref successfulRendezvous);
        }
        TestSpaceGate firstGate = environment.CreateGate(
            afterAcquire: JoinRendezvous);
        TestSpaceGate secondGate = environment.CreateGate(
            afterAcquire: JoinRendezvous);
        EfAnalysisJobStore firstContender = environment.CreateStore(
            spaceGate: firstGate);
        EfAnalysisJobStore secondContender = environment.CreateStore(
            spaceGate: secondGate);
        AnalysisJobTransitionResult[] results = await Task.WhenAll(
            Task.Run(() => firstContender.StartAsync(first, token), token),
            Task.Run(() => secondContender.StartAsync(second, token), token));

        Assert.Equal(2, Volatile.Read(ref successfulRendezvous));
        Assert.Single(
            results,
            result =>
                result.Status == AnalysisJobTransitionStatus.Applied);
        Assert.Single(
            results,
            result =>
                result.Status
                == AnalysisJobTransitionStatus.RevisionConflict);
        AnalysisJobReadResult current =
            await store.FindAsync(queued.Job.JobId, token);
        Assert.Equal(AnalysisJobState.Running, current.Snapshot?.Job.State);
        Assert.Equal(2, current.Snapshot?.Job.Revision);
        await using MediaDesktopDbContext context =
            await environment.Database
                .CreateContextFactory()
                .CreateDbContextAsync(token);
        Guid[] startTransitionIds =
        [
            firstTransitionId,
            secondTransitionId
        ];
        Assert.Equal(
            1,
            await context.AnalysisJobTransitions.CountAsync(
                row => row.JobId == queued.Job.JobId
                    && row.Kind == AnalysisJobTransitionKind.Start
                    && startTransitionIds.Contains(row.TransitionId),
                token));
        Assert.Equal(
            2,
            await context.AnalysisJobTransitions.CountAsync(
                row => row.JobId == queued.Job.JobId,
                token));
    }

    [Fact]
    public async Task Cleanup_only_preserves_the_real_first_cause_and_actual_commit()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using TestEnvironment environment =
            await TestEnvironment.CreateAsync(token);
        AnalysisJobSnapshot queued = Assert.IsType<AnalysisJobSnapshot>(
            (await environment.CreateStore().AcceptRequestAsync(
                environment.CreateAuthorizedRequest(),
                token)).Snapshot);
        var contextFailure =
            new InvalidOperationException("test.context_cleanup");
        var spaceFailure =
            new InvalidOperationException("test.space_cleanup");
        var diagnostics = new CapturingDiagnosticSink();
        TestSpaceGate failingGate = environment.CreateGate(
            afterContextDispose: () => throw contextFailure,
            afterSpaceDispose: () => throw spaceFailure);
        var failingStore = new EfAnalysisJobStore(
            environment.SpaceId,
            diagnostics,
            failingGate,
            controlAuthorityGate: null,
            timeProvider: environment.Clock);

        AnalysisJobReadResult result =
            await failingStore.FindAsync(queued.Job.JobId, token);

        Assert.Equal(AnalysisJobReadStatus.Unknown, result.Status);
        Assert.Equal("analysis.job.cleanup_unknown", result.ReasonCode);
        AnalysisJobStoreDiagnostic report = Assert.Single(diagnostics.Reports);
        AnalysisGrantExecutionDiagnostic failure =
            Assert.IsType<AnalysisGrantExecutionDiagnostic>(report.Failure);
        Assert.Equal("analysis.job.cleanup_unknown", failure.PrimaryCode);
        Assert.Equal(
            AnalysisGrantExecutionCleanupStage.ContextUse,
            failure.PrimaryStage);
        Assert.Same(contextFailure, failure.PrimaryCause);
        AnalysisGrantExecutionCleanupFailure remaining =
            Assert.Single(failure.CleanupFailures);
        Assert.Equal(
            AnalysisGrantExecutionCleanupStage.SpaceUse,
            remaining.Stage);
        Assert.Same(spaceFailure, remaining.Cause);

        AnalysisAuthorizedJobRequest writeRequest =
            environment.CreateAuthorizedRequest();
        AnalysisJobRequestResult writeResult =
            await failingStore.AcceptRequestAsync(writeRequest, token);

        Assert.Equal(AnalysisJobRequestStatus.Unknown, writeResult.Status);
        Assert.Equal("analysis.job.commit_unknown", writeResult.ReasonCode);
        Assert.Null(writeResult.Snapshot);
        IReadOnlyList<AnalysisJobStoreDiagnostic> reports =
            diagnostics.Reports;
        Assert.Equal(2, reports.Count);
        AnalysisGrantExecutionDiagnostic writeFailure =
            Assert.IsType<AnalysisGrantExecutionDiagnostic>(
                reports[1].Failure);
        Assert.Equal("analysis.job.commit_unknown", writeFailure.PrimaryCode);
        Assert.Equal(
            AnalysisGrantExecutionCleanupStage.ContextUse,
            writeFailure.PrimaryStage);
        Assert.Same(contextFailure, writeFailure.PrimaryCause);
        AnalysisGrantExecutionCleanupFailure writeRemaining =
            Assert.Single(writeFailure.CleanupFailures);
        Assert.Equal(
            AnalysisGrantExecutionCleanupStage.SpaceUse,
            writeRemaining.Stage);
        Assert.Same(spaceFailure, writeRemaining.Cause);

        await using MediaDesktopDbContext committedContext =
            await environment.Database
                .CreateContextFactory()
                .CreateDbContextAsync(token);
        AnalysisJobPersistenceRow committed = await committedContext
            .AnalysisJobs
            .SingleAsync(
                row => row.RequestId == writeRequest.Request.RequestId,
                token);
        Assert.Equal(AnalysisJobState.Queued, committed.JobState);
    }

    private static Task AssertJobSaveFailsAsync(
        TestEnvironment environment,
        Func<MediaDesktopDbContext, CancellationToken, Task> mutate,
        CancellationToken cancellationToken) =>
        AssertSaveFailsAsync(environment, mutate, cancellationToken);

    private static async Task AssertSaveFailsAsync(
        TestEnvironment environment,
        Func<MediaDesktopDbContext, CancellationToken, Task> mutate,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await environment.Database
                .CreateContextFactory()
                .CreateDbContextAsync(cancellationToken);
        await mutate(context, cancellationToken);
        await Assert.ThrowsAsync<DbUpdateException>(
            () => context.SaveChangesAsync(cancellationToken));
    }

    private sealed class TestEnvironment : IAsyncDisposable
    {
        private TestEnvironment(
            TestMediaDatabase database,
            SpaceId spaceId,
            SpaceContext spaceContext,
            AnalysisGrantSourceGeneration generation,
            Guid assetId,
            AnalysisGrant grant,
            AnalysisGrantValidationRequest authorization,
            MutableClock clock)
        {
            Database = database;
            SpaceId = spaceId;
            SpaceContext = spaceContext;
            Generation = generation;
            AssetId = assetId;
            Grant = grant;
            Authorization = authorization;
            Clock = clock;
        }

        internal TestMediaDatabase Database { get; }

        internal SpaceId SpaceId { get; }

        internal SpaceContext SpaceContext { get; }

        internal AnalysisGrantSourceGeneration Generation { get; }

        internal Guid AssetId { get; }

        internal AnalysisGrant Grant { get; }

        internal AnalysisGrantValidationRequest Authorization { get; }

        internal MutableClock Clock { get; }

        internal static async Task<TestEnvironment> CreateAsync(
            CancellationToken cancellationToken)
        {
            TestMediaDatabase database =
                await TestMediaDatabase.CreateAsync();
            try
            {
                await database.MigrateAsync();
                var spaceId = new SpaceId(Guid.NewGuid());
                var rootIdentity = new RootIdentity(
                    volumeSerialNumber: 1,
                    new string('2', 32));
                var dataRoot = new RootIdentitySnapshot(
                    rootIdentity,
                    Path.GetDirectoryName(database.DatabasePath)!,
                    ancestorIdentities: [],
                    ancestryVerified: true);
                var spaceContext = new SpaceContext(
                    new SpaceDescriptor(
                        spaceId,
                        "Synthetic Analysis job store space"),
                    dataRoot,
                    new string('A', 64));
                var generation = new AnalysisGrantSourceGeneration(
                    spaceId.Value,
                    sourceRevision: 7,
                    restoreGeneration: 1,
                    revocationGeneration: 0);
                var clock = new MutableClock(ConfirmationAtUtc);
                await using (MediaDesktopDbContext context =
                    await database
                        .CreateContextFactory()
                        .CreateDbContextAsync(cancellationToken))
                {
                    context
                        .Set<AnalysisSourceGenerationPersistenceRow>()
                        .Add(
                            AnalysisGrantPersistenceRowCodec.EncodeGeneration(
                                generation,
                                ConfirmationAtUtc));
                    Assert.Equal(
                        1,
                        await context.SaveChangesAsync(cancellationToken));
                }

                Guid assetId = await database.SeedFormalAssetAsync(
                    "persistent-analysis-job.png",
                    displayName: "Persistent analysis job",
                    metadataVersion: 3,
                    mediaKind: MediaKind.Image);
                var temporary = new TestEnvironment(
                    database,
                    spaceId,
                    spaceContext,
                    generation,
                    assetId,
                    grant: null!,
                    authorization: null!,
                    clock);
                AnalysisConsentSourceKey source =
                    await temporary.ConfirmAsync(
                        assetId,
                        "persistent-analysis-job-source",
                        cancellationToken);
                clock.Set(EvaluationAtUtc);
                AnalysisMetadataRuleRunAdmissionResult admission =
                    await temporary.AdmitGrantAsync(
                        source,
                        assetId,
                        cancellationToken);
                AnalysisGrantPersistenceRecord grant =
                    Assert.IsType<AnalysisGrantPersistenceRecord>(
                        admission.Grant);
                var authorization = new AnalysisGrantValidationRequest(
                    grant.Grant.GrantId,
                    grant.Grant.Target,
                    AnalysisWholeAssetLocator.Instance,
                    AnalysisCapability.MetadataRuleCandidates,
                    EvaluationAtUtc);
                return new TestEnvironment(
                    database,
                    spaceId,
                    spaceContext,
                    generation,
                    assetId,
                    grant.Grant,
                    authorization,
                    clock);
            }
            catch
            {
                await database.DisposeAsync();
                throw;
            }
        }

        internal EfAnalysisJobStore CreateStore(
            IAnalysisJobControlAuthorityGate? controlGate = null,
            IAnalysisJobStoreDiagnosticSink? diagnosticSink = null,
            TestSpaceGate? spaceGate = null) =>
            new(
                SpaceId,
                diagnosticSink ?? new CapturingDiagnosticSink(),
                spaceGate ?? CreateGate(),
                controlGate,
                Clock);

        internal TestSpaceGate CreateGate(
            Action? afterAcquire = null,
            Action? afterContextDispose = null,
            Action? afterSpaceDispose = null) =>
            new(
                SpaceContext,
                Database.CreateContextFactory(),
                afterAcquire,
                afterContextDispose,
                afterSpaceDispose);

        internal AnalysisAuthorizedJobRequest CreateAuthorizedRequest(
            AnalysisGrantValidationRequest? authorization = null,
            AnalysisRequestMode mode = AnalysisRequestMode.NewRequestOnly,
            DateTimeOffset? requestedAtUtc = null)
        {
            AnalysisGrantValidationRequest selectedAuthorization =
                authorization ?? Authorization;
            var facts = new AnalysisMetadataFacts(
                fileExtension: null,
                widthPixels: null,
                heightPixels: null,
                durationMilliseconds: null,
                declaredSourceDate: null,
                fileCreatedAtUtc: null,
                authors: [],
                albums: [],
                existingTags: []);
            var input = new AnalysisMetadataRuleInput(
                selectedAuthorization.Target,
                facts,
                allowedVocabulary: [],
                manualRevisions: []);
            string parameterFingerprint =
                AnalysisMetadataRuleParameters.ComputeFingerprint(
                    input,
                    AnalysisWholeAssetLocator.Instance);
            AnalysisIntentIdentity intent = AnalysisIntentIdentity.Create(
                selectedAuthorization.Target,
                AnalysisMetadataRuleProcessor.ProcessorIdentity,
                AnalysisWholeAssetLocator.Instance,
                parameterFingerprint);
            AnalysisJobRequest request = AnalysisJobRequest.Create(
                Guid.NewGuid(),
                intent,
                mode,
                retryOfJobId: null,
                requestedAtUtc ?? Clock.GetUtcNow());
            return new AnalysisAuthorizedJobRequest(
                request,
                selectedAuthorization,
                Generation);
        }

        internal async Task<AnalysisGrantValidationRequest>
            CreateAdditionalAuthorizationAsync(
                CancellationToken cancellationToken)
        {
            AnalysisConsentSourceKey source = await ConfirmAsync(
                AssetId,
                $"persistent-analysis-job-source-{Guid.NewGuid():N}",
                cancellationToken);
            AnalysisMetadataRuleRunAdmissionResult admission =
                await AdmitGrantAsync(
                    source,
                    AssetId,
                    cancellationToken);
            AnalysisGrantPersistenceRecord grant =
                Assert.IsType<AnalysisGrantPersistenceRecord>(
                    admission.Grant);
            return new AnalysisGrantValidationRequest(
                grant.Grant.GrantId,
                grant.Grant.Target,
                AnalysisWholeAssetLocator.Instance,
                AnalysisCapability.MetadataRuleCandidates,
                grant.Grant.IssuedAtUtc);
        }

        internal AnalysisClaimNextRequest CreateClaimRequest(
            DateTimeOffset claimedAt,
            TimeSpan lifetime,
            Guid? ownerId = null,
            Guid? ownershipToken = null) =>
            new(
                Guid.NewGuid(),
                SpaceId.Value,
                ownerId ?? Guid.NewGuid(),
                ownershipToken ?? Guid.NewGuid(),
                claimedAt,
                claimedAt.Add(lifetime),
                Authorization,
                Generation);

        internal AnalysisStartRequest CreateStartRequest(
            AnalysisJobSnapshot current,
            Guid transitionId,
            DateTimeOffset recordedAt,
            string? reasonCode = null)
        {
            AnalysisJobClaim claim = current.Job.Claim
                ?? throw new InvalidOperationException(
                    "A claimed job is required.");
            var transition = new AnalysisJobTransition(
                transitionId,
                current.Job.JobId,
                current.Job.Revision,
                AnalysisJobTransitionKind.Start,
                recordedAt,
                ClaimOwnerId: claim.OwnerId,
                OwnershipToken: claim.OwnershipToken,
                ReasonCode: reasonCode);
            return new AnalysisStartRequest(
                transition,
                Authorization,
                Generation);
        }

        internal AnalysisLeaseRenewalRequest CreateRenewalRequest(
            AnalysisJobSnapshot current,
            DateTimeOffset renewedAt,
            DateTimeOffset expiresAt)
        {
            AnalysisJobClaim claim = current.Job.Claim
                ?? throw new InvalidOperationException(
                    "A claimed job is required.");
            return new AnalysisLeaseRenewalRequest(
                Guid.NewGuid(),
                current.Job.JobId,
                current.Job.Revision,
                claim.OwnerId,
                claim.OwnershipToken,
                renewedAt,
                expiresAt,
                Authorization,
                Generation);
        }

        internal AnalysisJobControlRequest CreateControlRequest(
            AnalysisJobSnapshot current,
            AnalysisJobTransitionKind kind,
            DateTimeOffset recordedAt,
            string? reasonCode) =>
            CreateControlRequest(
                current.Job.JobId,
                current.Job.Revision,
                current.Job.Claim,
                kind,
                recordedAt,
                reasonCode);

        internal AnalysisJobControlRequest CreateControlRequest(
            Guid jobId,
            long expectedRevision,
            AnalysisJobClaim? claim,
            AnalysisJobTransitionKind kind,
            DateTimeOffset recordedAt,
            string? reasonCode)
        {
            var transition = new AnalysisJobTransition(
                Guid.NewGuid(),
                jobId,
                expectedRevision,
                kind,
                recordedAt,
                ClaimOwnerId: claim?.OwnerId,
                OwnershipToken: claim?.OwnershipToken,
                ReasonCode: reasonCode);
            var authority = new AnalysisJobControlAuthority(
                Guid.NewGuid(),
                SpaceId.Value,
                jobId,
                Purpose(kind),
                authorityRevision: 0,
                recordedAt.AddSeconds(-5),
                recordedAt.AddMinutes(2));
            return new AnalysisJobControlRequest(transition, authority);
        }

        internal async Task CorruptSnapshotAsync(
            Guid jobId,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Database
                    .CreateContextFactory()
                    .CreateDbContextAsync(cancellationToken);
            AnalysisJobPersistenceRow row = await context
                .AnalysisJobs
                .SingleAsync(value => value.JobId == jobId, cancellationToken);
            row.SnapshotSha256 = new string('F', 64);
            Assert.Equal(1, await context.SaveChangesAsync(cancellationToken));
        }

        internal async Task AdvanceRevocationGenerationAsync(
            CancellationToken cancellationToken)
        {
            var revoked = new AnalysisGrantSourceGeneration(
                SpaceId.Value,
                Generation.SourceRevision,
                Generation.RestoreGeneration,
                Generation.RevocationGeneration + 1);
            AnalysisSourceGenerationPersistenceRow encoded =
                AnalysisGrantPersistenceRowCodec.EncodeGeneration(
                    revoked,
                    Clock.GetUtcNow());
            await using MediaDesktopDbContext context =
                await Database
                    .CreateContextFactory()
                    .CreateDbContextAsync(cancellationToken);
            int changed = await context
                .Set<AnalysisSourceGenerationPersistenceRow>()
                .Where(row => row.SpaceId == SpaceId.Value)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(
                            row => row.RevocationGeneration,
                            encoded.RevocationGeneration)
                        .SetProperty(
                            row => row.UpdatedAtUtc,
                            encoded.UpdatedAtUtc)
                        .SetProperty(
                            row => row.RecordSha256,
                            encoded.RecordSha256),
                    cancellationToken);
            Assert.Equal(1, changed);
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();

        private async Task<AnalysisConsentSourceKey> ConfirmAsync(
            Guid assetId,
            string sourceId,
            CancellationToken cancellationToken)
        {
            AnalysisConsentSourceKey source =
                AnalysisConsentSourceKey.Create(
                    SpaceId.Value,
                    AnalysisGrantSourceKind.ExplicitAssetSelection,
                    sourceId);
            var request = new AnalysisConsentConfirmationRequest(
                Guid.NewGuid(),
                source,
                expectedAuthorizationRevision: 0,
                Generation,
                [
                    new AnalysisConsentSelectionExpectation(
                        assetId,
                        expectedMetadataVersion: 3,
                        AnalysisWholeAssetLocator.Instance)
                ],
                [AnalysisCapability.MetadataRuleCandidates],
                new AnalysisConsentTimePolicy(
                    ScopeStartsAtUtc,
                    EvaluationAtUtc.AddMinutes(30)));
            var coordinator = new EfAnalysisConsentSourceCoordinator(
                SpaceId,
                CreateGate(),
                Clock);
            AnalysisConsentSourceCommitResult result =
                await coordinator.ConfirmAsync(
                    request,
                    cancellationToken);
            Assert.Equal(
                AnalysisConsentSourceCommitStatus.Committed,
                result.Status);
            Assert.IsType<AnalysisConsentOperationReceipt>(result.Receipt);
            return source;
        }

        private async Task<AnalysisMetadataRuleRunAdmissionResult>
            AdmitGrantAsync(
                AnalysisConsentSourceKey source,
                Guid assetId,
                CancellationToken cancellationToken)
        {
            var admission = new AnalysisMetadataRuleRunAdmission(
                SpaceId,
                CreateGate(),
                new CapturingAdmissionDiagnosticSink(),
                Clock);
            AnalysisMetadataRuleRunAdmissionResult result =
                await admission.AdmitAsync(
                    AnalysisMetadataRuleRunRequest.Create(source, assetId),
                    cancellationToken);
            Assert.Equal(
                AnalysisMetadataRuleRunAdmissionStatus.Ready,
                result.Status);
            Assert.True(result.IsReady);
            return result;
        }

        private static AnalysisJobControlPurpose Purpose(
            AnalysisJobTransitionKind kind) =>
            kind switch
            {
                AnalysisJobTransitionKind.CancelQueued
                    or AnalysisJobTransitionKind.CancelInterrupted
                    or AnalysisJobTransitionKind.RequestCancellation
                    or AnalysisJobTransitionKind.ConfirmCancellation =>
                    AnalysisJobControlPurpose.Cancel,
                AnalysisJobTransitionKind.Interrupt =>
                    AnalysisJobControlPurpose.Interrupt,
                AnalysisJobTransitionKind.Fail =>
                    AnalysisJobControlPurpose.Failure,
                AnalysisJobTransitionKind.ReconcileAfterRestart =>
                    AnalysisJobControlPurpose.ReconcileAfterRestart,
                AnalysisJobTransitionKind.MarkStale =>
                    AnalysisJobControlPurpose.MarkStale,
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
    }

    private sealed class TestSpaceGate(
        SpaceContext context,
        IDbContextFactory<MediaDesktopDbContext> contexts,
        Action? afterAcquire,
        Action? afterContextDispose,
        Action? afterSpaceDispose)
        : IAnalysisGrantPersistenceSpaceGate
    {
        private int _acquisitions;

        internal int Acquisitions => Volatile.Read(ref _acquisitions);

        public ValueTask<
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>> AcquireAsync(
            SpaceId expectedSpaceId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _acquisitions);
            if (expectedSpaceId != context.SpaceId)
            {
                return ValueTask.FromResult(
                    AnalysisGrantPersistenceGateResult<
                        IAnalysisGrantPersistenceSpaceUse>.Unauthorized(
                        "test.space_mismatch"));
            }
            afterAcquire?.Invoke();
            IAnalysisGrantPersistenceSpaceUse use =
                new TestSpaceUse(
                    context,
                    contexts,
                    afterContextDispose,
                    afterSpaceDispose);
            return ValueTask.FromResult(
                AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceSpaceUse>.Verified(use));
        }
    }

    private sealed class TestSpaceUse(
        SpaceContext context,
        IDbContextFactory<MediaDesktopDbContext> contexts,
        Action? afterContextDispose,
        Action? afterSpaceDispose)
        : IAnalysisGrantPersistenceSpaceUse
    {
        private readonly TestRootClaimLease _lease = new(context);
        private int _opened;

        public SpaceContext Context { get; } = context;

        public RootIdentity DatabaseIdentity { get; } = context.DataRoot.Identity;

        public IRootClaimLease ManagedLease => _lease;

        public async ValueTask<IAnalysisGrantPersistenceContextUse>
            OpenContextAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref _opened, 1) != 0)
            {
                throw new InvalidOperationException(
                    "test.space_context_single_use");
            }
            MediaDesktopDbContext context = await contexts
                .CreateDbContextAsync(cancellationToken);
            return new TestContextUse(context, afterContextDispose);
        }

        public async ValueTask DisposeAsync()
        {
            await _lease.DisposeAsync();
            afterSpaceDispose?.Invoke();
        }
    }

    private sealed class TestContextUse(
        MediaDesktopDbContext context,
        Action? afterDispose)
        : IAnalysisGrantPersistenceContextUse
    {
        public MediaDesktopDbContext Context { get; } = context;

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            afterDispose?.Invoke();
        }
    }

    private sealed class TestRootClaimLease : IRootClaimLease
    {
        private int _disposed;

        internal TestRootClaimLease(SpaceContext context)
        {
            Context = context;
            Reference = new RootClaimLeaseReference(
                Guid.NewGuid(),
                Guid.NewGuid(),
                context.SpaceId,
                context.DataRoot.Identity);
        }

        public SpaceContext Context { get; }

        public RootClaimLeaseReference Reference { get; }

        public void Dispose() =>
            Interlocked.Exchange(ref _disposed, 1);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class MutableClock(DateTimeOffset utcNow) : TimeProvider
    {
        private readonly object _sync = new();
        private DateTimeOffset _utcNow = utcNow;
        private readonly Queue<DateTimeOffset> _scriptedReads = [];

        public override DateTimeOffset GetUtcNow()
        {
            lock (_sync)
            {
                if (_scriptedReads.TryDequeue(out DateTimeOffset scripted))
                {
                    _utcNow = scripted;
                }
                return _utcNow;
            }
        }

        internal void Set(DateTimeOffset utcNow)
        {
            lock (_sync)
            {
                _utcNow = utcNow;
            }
        }

        internal void Script(params DateTimeOffset[] values)
        {
            lock (_sync)
            {
                _scriptedReads.Clear();
                foreach (DateTimeOffset value in values)
                {
                    _scriptedReads.Enqueue(value);
                }
            }
        }

    }

    private sealed class CapturingDiagnosticSink
        : IAnalysisJobStoreDiagnosticSink
    {
        private readonly object _sync = new();
        private readonly List<AnalysisJobStoreDiagnostic> _reports = [];

        internal IReadOnlyList<AnalysisJobStoreDiagnostic> Reports
        {
            get
            {
                lock (_sync)
                {
                    return _reports.ToArray();
                }
            }
        }

        public ValueTask ReceiveAsync(
            AnalysisJobStoreDiagnostic diagnostic,
            CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                _reports.Add(diagnostic);
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CapturingAdmissionDiagnosticSink
        : IAnalysisMetadataRuleRunAdmissionDiagnosticSink
    {
        private readonly List<AnalysisMetadataRuleRunAdmissionDiagnostic>
            _reports = [];

        internal IReadOnlyList<AnalysisMetadataRuleRunAdmissionDiagnostic>
            Reports => _reports;

        public ValueTask ReceiveAsync(
            AnalysisMetadataRuleRunAdmissionDiagnostic diagnostic)
        {
            _reports.Add(diagnostic);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ThrowingDiagnosticSink(Exception failure)
        : IAnalysisJobStoreDiagnosticSink
    {
        public ValueTask ReceiveAsync(
            AnalysisJobStoreDiagnostic diagnostic,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw failure;
        }
    }

    private sealed class AllowControlAuthorityGate(Func<Task>? beforeVerify = null)
        : IAnalysisJobControlAuthorityGate
    {
        private int _entries;

        internal int Entries => Volatile.Read(ref _entries);

        public async ValueTask<
            AnalysisGrantPersistenceGateResult<
                IAnalysisJobControlAuthorization>> AuthorizeAsync(
            SpaceId expectedSpaceId,
            IAnalysisGrantPersistenceSpaceUse spaceUse,
            MediaDesktopDbContext context,
            Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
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
            Interlocked.Increment(ref _entries);
            if (expectedSpaceId.Value != current.Job.Intent.SpaceId
                || request.Authority.SpaceId != expectedSpaceId.Value
                || request.Authority.JobId != current.Job.JobId
                || request.Transition.JobId != current.Job.JobId
                || trustedNowUtc < request.Authority.IssuedAtUtc
                || trustedNowUtc >= request.Authority.ExpiresAtUtc)
            {
                return AnalysisGrantPersistenceGateResult<
                    IAnalysisJobControlAuthorization>.Unauthorized(
                    "test.control_authority_mismatch");
            }
            if (beforeVerify is not null)
            {
                await beforeVerify();
            }
            return AnalysisGrantPersistenceGateResult<
                IAnalysisJobControlAuthorization>.Verified(
                new ControlAuthorization(
                    request,
                    current.Job.Revision));
        }
    }

    private sealed class ControlAuthorization(
        AnalysisJobControlRequest request,
        long expectedJobRevision)
        : IAnalysisJobControlAuthorization
    {
        public AnalysisJobControlRequest BoundRequest { get; } = request;

        public long ExpectedJobRevision { get; } = expectedJobRevision;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
