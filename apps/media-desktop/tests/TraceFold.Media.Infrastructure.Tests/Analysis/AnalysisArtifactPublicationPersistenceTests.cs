using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Persistence.Analysis;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Analysis;

/// <summary>
/// Isolated SQLite definitions for the atomic Artifact/Publication path. The
/// dormant Artifact and Manual mappings are installed only by this file's
/// synthetic model; the product context remains unchanged.
/// </summary>
public sealed class AnalysisArtifactPublicationPersistenceTests
{
    private const string ApprovalSourceId = "publication-source";
    private const string ExtensionRule = "metadata.extension.category";
    private const string AuthorRule = "metadata.author.vocabulary";
    private const string ExtensionExplanation =
        "The explicit file extension matches this media category.";
    private const string AuthorExplanation =
        "The explicit author matches the allowed vocabulary.";

    private static readonly DateTimeOffset ScopeStartsAtUtc =
        new(2026, 11, 14, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ManualRevisionAtUtc =
        ScopeStartsAtUtc.AddMinutes(4);
    private static readonly DateTimeOffset ApprovalAtUtc =
        ScopeStartsAtUtc.AddMinutes(5);
    private static readonly DateTimeOffset GrantIssuedAtUtc =
        ScopeStartsAtUtc.AddMinutes(6);
    private static readonly DateTimeOffset RequestedAtUtc =
        ScopeStartsAtUtc.AddMinutes(7);
    private static readonly DateTimeOffset ClaimedAtUtc =
        ScopeStartsAtUtc.AddMinutes(8);
    private static readonly DateTimeOffset RunningAtUtc =
        ScopeStartsAtUtc.AddMinutes(9);
    private static readonly DateTimeOffset EvaluationAtUtc =
        ScopeStartsAtUtc.AddMinutes(10);
    private static readonly DateTimeOffset ArtifactGeneratedAtUtc =
        ScopeStartsAtUtc.AddSeconds(610);
    private static readonly DateTimeOffset CompletedAtUtc =
        ScopeStartsAtUtc.AddMinutes(11);
    private static readonly DateTimeOffset ClaimExpiresAtUtc =
        ScopeStartsAtUtc.AddHours(1);
    private static readonly DateTimeOffset ScopeExpiresAtUtc =
        ScopeStartsAtUtc.AddHours(2);

    [Fact]
    public async Task New_publication_atomically_completes_and_acknowledges()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "new-publication",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest request =
            environment.CreatePublicationRequest(job);

        AnalysisArtifactPublishResult result =
            await environment.CreateStore().PublishAndCompleteAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            AnalysisArtifactPublishStatus.PublishedAndCompleted,
            result.Status);
        AnalysisArtifactPublicationRecord publication =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                result.Publication);
        AnalysisJobSnapshot completed =
            Assert.IsType<AnalysisJobSnapshot>(result.Job);
        Assert.Equal(job.Job.JobId, publication.CreatorJobId);
        Assert.Equal(request.Artifact.ArtifactId, publication.Artifact.ArtifactId);
        Assert.Equal(environment.ManualFingerprint, publication.ManualStateFingerprint);
        Assert.Equal(AnalysisJobState.Completed, completed.Job.State);
        Assert.Equal(job.Job.Revision + 1, completed.Job.Revision);
        Assert.Equal(publication.Artifact.ArtifactId, completed.Job.ArtifactId);

        RowCounts counts = await environment.ReadCountsAsync();
        Assert.Equal(1, counts.Artifacts);
        Assert.Equal(1, counts.Publications);
        Assert.Equal(1, counts.Selections);
        Assert.Equal(1, counts.Transitions);
        Assert.Equal(1, counts.Acknowledgements);

        AnalysisArtifactPersistenceRow artifactRow =
            await environment.ReadArtifactRowAsync(publication.Artifact.ArtifactId);
        Assert.Equal(job.Job.JobId, artifactRow.CreatorJobId);
        Assert.Equal(
            publication.Artifact.PayloadSha256,
            artifactRow.PayloadSha256);
        AnalysisArtifactSelectionPersistenceRow selection =
            await environment.ReadSelectionRowAsync(job.Job.JobId);
        Assert.Equal(publication.Artifact.ArtifactId, selection.ArtifactId);
        AnalysisJobAcknowledgementPersistenceRow acknowledgement =
            await environment.ReadAcknowledgementAsync(request.OperationId);
        Assert.Equal(
            nameof(AnalysisArtifactPublishStatus.PublishedAndCompleted),
            acknowledgement.ResultStatus);
        AnalysisArtifactPublicationRecord acknowledged =
            AnalysisArtifactPublicationAckJsonCodec.Decode(
                Assert.IsType<string>(acknowledgement.PublicationJson),
                Assert.IsType<int>(acknowledgement.PublicationUtf8Bytes),
                Assert.IsType<string>(acknowledgement.PublicationSha256));
        Assert.Equal(publication.Artifact.ArtifactId, acknowledged.Artifact.ArtifactId);
        Assert.Equal(publication.ManualStateFingerprint, acknowledged.ManualStateFingerprint);
    }

    [Fact]
    public async Task Known_absent_manual_head_allows_publication()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: false,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "known-absent-manual",
            TestContext.Current.CancellationToken);
        string emptyFingerprint =
            AnalysisManualStateFingerprint.Compute(
                environment.ManualScope,
                head: null);
        AnalysisArtifactPublicationRequest request =
            environment.CreatePublicationRequest(
                job,
                expectedManualStateFingerprint: emptyFingerprint);

        AnalysisArtifactPublishResult result =
            await environment.CreateStore().PublishAndCompleteAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            AnalysisArtifactPublishStatus.PublishedAndCompleted,
            result.Status);
        Assert.Equal(
            emptyFingerprint,
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                result.Publication).ManualStateFingerprint);
    }

    [Fact]
    public async Task Cross_job_same_tuple_reuses_original_artifact_and_creator()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed firstJob = await environment.AddRunningJobAsync(
            "reuse-first",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest firstRequest =
            environment.CreatePublicationRequest(firstJob);
        AnalysisArtifactPublishResult first =
            await environment.CreateStore().PublishAndCompleteAsync(
                firstRequest,
                TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord firstPublication =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                first.Publication);

        JobSeed secondJob = await environment.AddRunningJobAsync(
            "reuse-second",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest secondRequest =
            environment.CreatePublicationRequest(
                secondJob,
                artifactId: Guid.NewGuid());
        AnalysisArtifactPublishResult second =
            await environment.CreateStore().PublishAndCompleteAsync(
                secondRequest,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            AnalysisArtifactPublishStatus.ExistingSameTuple,
            second.Status);
        AnalysisArtifactPublicationRecord reused =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                second.Publication);
        Assert.Equal(firstJob.Job.JobId, reused.CreatorJobId);
        Assert.Equal(
            firstPublication.Artifact.ArtifactId,
            reused.Artifact.ArtifactId);
        AnalysisJobSnapshot completedSecond =
            Assert.IsType<AnalysisJobSnapshot>(second.Job);
        Assert.Equal(secondJob.Job.JobId, completedSecond.Job.JobId);
        Assert.Equal(
            reused.Artifact.ArtifactId,
            completedSecond.Job.ArtifactId);

        RowCounts counts = await environment.ReadCountsAsync();
        Assert.Equal(1, counts.Artifacts);
        Assert.Equal(1, counts.Publications);
        Assert.Equal(2, counts.Selections);
        Assert.Equal(2, counts.Acknowledgements);
        AnalysisJobAcknowledgementPersistenceRow acknowledgement =
            await environment.ReadAcknowledgementAsync(
                secondRequest.OperationId);
        Assert.Equal(
            nameof(AnalysisArtifactPublishStatus.ExistingSameTuple),
            acknowledgement.ResultStatus);
    }

    [Fact]
    public async Task Different_parent_tuple_remains_a_distinct_lineage_artifact()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed firstJob = await environment.AddRunningJobAsync(
            "lineage-first",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest firstRequest =
            environment.CreatePublicationRequest(firstJob);
        AnalysisArtifactPublishResult first =
            await environment.CreateStore().PublishAndCompleteAsync(
                firstRequest,
                TestContext.Current.CancellationToken);
        AnalysisArtifact publishedFirst =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                first.Publication).Artifact;

        JobSeed secondJob = await environment.AddRunningJobAsync(
            "lineage-second",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest secondRequest =
            environment.CreatePublicationRequest(
                secondJob,
                parents: [publishedFirst.ArtifactId]);
        AnalysisArtifactPublishResult second =
            await environment.CreateStore().PublishAndCompleteAsync(
                secondRequest,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            AnalysisArtifactPublishStatus.PublishedAndCompleted,
            second.Status);
        AnalysisArtifactPublicationRecord secondPublication =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                second.Publication);
        Assert.NotEqual(
            publishedFirst.ArtifactId,
            secondPublication.Artifact.ArtifactId);
        Assert.Equal(secondJob.Job.JobId, secondPublication.CreatorJobId);
        Assert.Equal(
            [publishedFirst.ArtifactId],
            secondPublication.Artifact.ParentArtifactIds);

        RowCounts counts = await environment.ReadCountsAsync();
        Assert.Equal(2, counts.Artifacts);
        Assert.Equal(2, counts.Publications);
        Assert.Equal(2, counts.Selections);
    }

    [Fact]
    public async Task Shared_ancestor_lineage_publishes_without_false_cycle()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed firstJob = await environment.AddRunningJobAsync(
            "diamond-first",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest firstRequest =
            environment.CreatePublicationRequest(firstJob);
        AnalysisArtifactPublishResult first =
            await environment.CreateStore().PublishAndCompleteAsync(
                firstRequest,
                TestContext.Current.CancellationToken);
        Guid firstArtifactId =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                first.Publication).Artifact.ArtifactId;

        JobSeed secondJob = await environment.AddRunningJobAsync(
            "diamond-second",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest secondRequest =
            environment.CreatePublicationRequest(
                secondJob,
                parents: [firstArtifactId]);
        AnalysisArtifactPublishResult second =
            await environment.CreateStore().PublishAndCompleteAsync(
                secondRequest,
                TestContext.Current.CancellationToken);
        Guid secondArtifactId =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                second.Publication).Artifact.ArtifactId;

        JobSeed thirdJob = await environment.AddRunningJobAsync(
            "diamond-third",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest thirdRequest =
            environment.CreatePublicationRequest(
                thirdJob,
                parents: [firstArtifactId, secondArtifactId]);
        AnalysisArtifactPublishResult third =
            await environment.CreateStore().PublishAndCompleteAsync(
                thirdRequest,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            AnalysisArtifactPublishStatus.PublishedAndCompleted,
            third.Status);
        AnalysisArtifactPublicationRecord diamond =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                third.Publication);
        Guid[] expectedParents =
            [firstArtifactId, secondArtifactId];
        Array.Sort(expectedParents);
        Assert.Equal(
            expectedParents,
            diamond.Artifact.ParentArtifactIds);
        Assert.Equal(3, (await environment.ReadCountsAsync()).Artifacts);
    }

    [Fact]
    public async Task Existing_multi_node_cycle_fails_closed()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed firstJob = await environment.AddRunningJobAsync(
            "cycle-first",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest firstRequest =
            environment.CreatePublicationRequest(firstJob);
        AnalysisArtifactPublishResult first =
            await environment.CreateStore().PublishAndCompleteAsync(
                firstRequest,
                TestContext.Current.CancellationToken);
        AnalysisArtifact firstArtifact =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                first.Publication).Artifact;

        JobSeed secondJob = await environment.AddRunningJobAsync(
            "cycle-second",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest secondRequest =
            environment.CreatePublicationRequest(
                secondJob,
                parents: [firstArtifact.ArtifactId]);
        AnalysisArtifactPublishResult second =
            await environment.CreateStore().PublishAndCompleteAsync(
                secondRequest,
                TestContext.Current.CancellationToken);
        AnalysisArtifact secondArtifact =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                second.Publication).Artifact;
        await environment.CreateStoredCycleAsync(
            firstArtifact,
            secondArtifact.ArtifactId);

        JobSeed thirdJob = await environment.AddRunningJobAsync(
            "cycle-third",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest thirdRequest =
            environment.CreatePublicationRequest(
                thirdJob,
                parents: [firstArtifact.ArtifactId]);
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactPublishResult result =
            await environment.CreateStore().PublishAndCompleteAsync(
                thirdRequest,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactPublishStatus.Unknown, result.Status);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Fact]
    public async Task Exact_publication_replay_returns_historical_result_without_new_rows()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "replay",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest request =
            environment.CreatePublicationRequest(job);
        EfAnalysisJobStore store = environment.CreateStore();

        AnalysisArtifactPublishResult first =
            await store.PublishAndCompleteAsync(
                request,
                TestContext.Current.CancellationToken);
        RowCounts beforeReplay = await environment.ReadCountsAsync();
        AnalysisArtifactPublishResult replay =
            await store.PublishAndCompleteAsync(
                request,
                TestContext.Current.CancellationToken);
        RowCounts afterReplay = await environment.ReadCountsAsync();

        Assert.Equal(
            AnalysisArtifactPublishStatus.PublishedAndCompleted,
            first.Status);
        Assert.Equal(AnalysisArtifactPublishStatus.Replayed, replay.Status);
        Assert.Equal(
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                first.Publication).Artifact.ArtifactId,
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                replay.Publication).Artifact.ArtifactId);
        Assert.Equal(beforeReplay, afterReplay);
    }

    [Fact]
    public async Task Changed_effect_on_the_same_operation_is_a_conflict()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "changed-effect",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest firstRequest =
            environment.CreatePublicationRequest(job);
        EfAnalysisJobStore store = environment.CreateStore();
        await store.PublishAndCompleteAsync(
            firstRequest,
            TestContext.Current.CancellationToken);
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactPublicationRequest changed =
            environment.CreatePublicationRequest(
                job,
                artifactId: Guid.NewGuid(),
                payload: Payload(
                    ("image", ExtensionRule, ExtensionExplanation),
                    ("author", AuthorRule, AuthorExplanation)),
                transitionId: firstRequest.OperationId);
        AnalysisArtifactPublishResult result =
            await store.PublishAndCompleteAsync(
                changed,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactPublishStatus.Conflict, result.Status);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Fact]
    public async Task Wrong_operation_family_for_publication_is_a_conflict()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed publicationJob = await environment.AddRunningJobAsync(
            "wrong-family-publication",
            TestContext.Current.CancellationToken);
        EfAnalysisJobStore store = environment.CreateStore();
        AnalysisJobRequest requestOperation = AnalysisJobRequest.Create(
            Guid.NewGuid(),
            publicationJob.Snapshot.Request.Intent,
            AnalysisRequestMode.NewRequestOnly,
            retryOfJobId: null,
            EvaluationAtUtc);
        AnalysisJobRequestResult accepted =
            await store.AcceptRequestAsync(
                new AnalysisAuthorizedJobRequest(
                    requestOperation,
                    environment.Authorization,
                    environment.Generation),
                TestContext.Current.CancellationToken);
        Assert.Equal(AnalysisJobRequestStatus.Created, accepted.Status);
        AnalysisArtifactPublicationRequest publicationRequest =
            environment.CreatePublicationRequest(
                publicationJob,
                transitionId: requestOperation.RequestId);
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactPublishResult result =
            await store.PublishAndCompleteAsync(
                publicationRequest,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactPublishStatus.Conflict, result.Status);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Fact]
    public async Task Internally_consistent_ack_with_wrong_job_is_unknown()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed requestJob = await environment.AddRunningJobAsync(
            "wrong-association-request",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest request =
            environment.CreatePublicationRequest(requestJob);
        AnalysisArtifactPublishResult first =
            await environment.CreateStore().PublishAndCompleteAsync(
                request,
                TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                first.Publication);
        JobSeed wrongJob = await environment.AddRunningJobAsync(
            "wrong-association-job",
            TestContext.Current.CancellationToken);
        await environment.ReplaceAcknowledgementWithWrongJobAsync(
            request,
            wrongJob,
            publication);
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactPublishResult result =
            await environment.CreateStore().PublishAndCompleteAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactPublishStatus.Unknown, result.Status);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Theory]
    [InlineData("invalid-json")]
    [InlineData("wrong-publication-hash")]
    [InlineData("wrong-ack-record-hash")]
    public async Task Malformed_publication_acknowledgement_is_unknown(
        string corruption)
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            $"malformed-{corruption}",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest request =
            environment.CreatePublicationRequest(job);
        EfAnalysisJobStore store = environment.CreateStore();
        await store.PublishAndCompleteAsync(
            request,
            TestContext.Current.CancellationToken);
        RowCounts before = await environment.ReadCountsAsync();
        await environment.CorruptAcknowledgementAsync(
            request.OperationId,
            corruption,
            TestContext.Current.CancellationToken);

        AnalysisArtifactPublishResult result =
            await store.PublishAndCompleteAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactPublishStatus.Unknown, result.Status);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Theory]
    [InlineData("artifact-record-hash")]
    [InlineData("publication-record-hash")]
    [InlineData("creator-selection-mismatch")]
    public async Task Corrupt_stored_publication_rows_fail_closed(
        string corruption)
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed firstJob = await environment.AddRunningJobAsync(
            $"bad-row-{corruption}-first",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest firstRequest =
            environment.CreatePublicationRequest(firstJob);
        AnalysisArtifactPublishResult first =
            await environment.CreateStore().PublishAndCompleteAsync(
                firstRequest,
                TestContext.Current.CancellationToken);
        Guid artifactId =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                first.Publication).Artifact.ArtifactId;
        await environment.CorruptStoredPublicationRowsAsync(
            artifactId,
            corruption);
        JobSeed secondJob = await environment.AddRunningJobAsync(
            $"bad-row-{corruption}-second",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest secondRequest =
            environment.CreatePublicationRequest(
                secondJob,
                artifactId: Guid.NewGuid());
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactPublishResult result =
            await environment.CreateStore().PublishAndCompleteAsync(
                secondRequest,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactPublishStatus.Unknown, result.Status);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Theory]
    [InlineData("revision")]
    [InlineData("state")]
    [InlineData("claim-owner")]
    [InlineData("lease-expired")]
    public async Task Job_state_claim_and_lease_conflicts_write_nothing(
        string mutation)
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            $"job-{mutation}",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest request =
            environment.CreatePublicationRequest(job);
        await environment.MutateJobAsync(job, mutation);

        AnalysisArtifactPublishResult result =
            await environment.CreateStore().PublishAndCompleteAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactPublishStatus.Conflict, result.Status);
        await environment.AssertNoPublicationMutationAsync();
    }

    [Theory]
    [InlineData("source-generation")]
    [InlineData("current-target")]
    [InlineData("grant-revoked")]
    [InlineData("manual-fingerprint")]
    public async Task Authorization_target_and_manual_conflicts_write_nothing(
        string mutation)
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            $"authority-{mutation}",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest request =
            environment.CreatePublicationRequest(
                job,
                expectedManualStateFingerprint:
                    mutation == "manual-fingerprint"
                        ? environment.EmptyManualFingerprint
                        : environment.ManualFingerprint);
        if (mutation != "manual-fingerprint")
        {
            await environment.MutateAuthorizationAsync(mutation);
        }

        AnalysisArtifactPublishResult result =
            await environment.CreateStore().PublishAndCompleteAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            mutation == "manual-fingerprint"
                ? AnalysisArtifactPublishStatus.Conflict
                : AnalysisArtifactPublishStatus.Unauthorized,
            result.Status);
        await environment.AssertNoPublicationMutationAsync();
    }

    [Theory]
    [InlineData(FixtureModel.NoArtifact)]
    [InlineData(FixtureModel.ArtifactOnly)]
    [InlineData(FixtureModel.NoJob)]
    [InlineData(FixtureModel.NoAcknowledgement)]
    public async Task Missing_artifact_manual_job_or_ack_models_report_exact_unavailable(
        FixtureModel model)
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                model,
                seedManualHead: false,
                TestContext.Current.CancellationToken);
        JobSeed job = model == FixtureModel.NoJob
            ? environment.CreateUnpersistedJob(
                $"missing-model-{model}")
            : await environment.AddRunningJobAsync(
                $"missing-model-{model}",
                TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest request =
            environment.CreatePublicationRequest(job);

        AnalysisArtifactPublishResult result =
            await environment.CreateStore().PublishAndCompleteAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactPublishStatus.Unknown, result.Status);
        await environment.AssertNoPublicationMutationAsync();
        if (model is FixtureModel.NoJob
            or FixtureModel.NoAcknowledgement)
        {
            Assert.Equal(
                "analysis.artifact.publication.model_unavailable",
                result.ReasonCode);
            Assert.False(
                await environment.TableExistsAsync(
                    "analysis_job_acknowledgements"));
            if (model == FixtureModel.NoJob)
            {
                Assert.False(
                    await environment.TableExistsAsync("analysis_jobs"));
            }
            else
            {
                Assert.True(
                    await environment.TableExistsAsync("analysis_jobs"));
            }
        }
        else if (model == FixtureModel.NoArtifact)
        {
            Assert.Equal(
                "analysis.artifact.publication.model_unavailable",
                result.ReasonCode);
            Assert.False(await environment.TableExistsAsync("analysis_artifacts"));
        }
        else
        {
            Assert.Contains(
                "manual",
                Assert.IsType<string>(result.ReasonCode),
                StringComparison.OrdinalIgnoreCase);
            Assert.True(await environment.TableExistsAsync("analysis_artifacts"));
        }
    }

    [Fact]
    public async Task Historical_ack_replays_when_artifact_and_manual_models_are_absent()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "historical-ack-without-artifact-model",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest request =
            environment.CreatePublicationRequest(job);
        AnalysisArtifactPublishResult first =
            await environment.CreateStore().PublishAndCompleteAsync(
                request,
                TestContext.Current.CancellationToken);
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactPublishResult replay =
            await environment.CreateStoreWithModel(FixtureModel.NoArtifact)
                .PublishAndCompleteAsync(
                    request,
                    TestContext.Current.CancellationToken);

        Assert.Equal(
            AnalysisArtifactPublishStatus.PublishedAndCompleted,
            first.Status);
        Assert.Equal(AnalysisArtifactPublishStatus.Replayed, replay.Status);
        Assert.Equal(
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                first.Publication).Artifact.ArtifactId,
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                replay.Publication).Artifact.ArtifactId);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Fact]
    public async Task Artifact_id_collision_with_a_different_tuple_is_unknown()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "artifact-collision",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest request =
            environment.CreatePublicationRequest(job);
        await environment.InsertConflictingArtifactRowAsync(
            job,
            request.Artifact.ArtifactId,
            TestContext.Current.CancellationToken);

        AnalysisArtifactPublishResult result =
            await environment.CreateStore().PublishAndCompleteAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactPublishStatus.Unknown, result.Status);
        Assert.Equal(1, (await environment.ReadCountsAsync()).Artifacts);
        await environment.AssertNoPublicationMutationAsync(
            expectedArtifacts: 1);
    }

    [Fact]
    public async Task Stale_candidate_artifact_is_rejected_before_writing()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "stale-candidate",
            TestContext.Current.CancellationToken);
        AnalysisArtifact stale = environment.CreateArtifact(job)
            .MarkStale("test.changed", ArtifactGeneratedAtUtc.AddSeconds(1));
        AnalysisArtifactPublicationRequest request =
            environment.CreatePublicationRequest(
                job,
                artifact: stale);

        AnalysisArtifactPublishResult result =
            await environment.CreateStore().PublishAndCompleteAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactPublishStatus.Conflict, result.Status);
        await environment.AssertNoPublicationMutationAsync();
    }

    [Fact]
    public async Task Save_failure_rolls_back_all_new_rows_and_preserves_first_failure()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "save-failure",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest request =
            environment.CreatePublicationRequest(job);
        await environment.CreateSelectionFailureTriggerAsync();
        var diagnostics = new CapturingDiagnosticSink();

        AnalysisArtifactPublishResult result =
            await environment.CreateStore(diagnostics)
                .PublishAndCompleteAsync(
                    request,
                    TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactPublishStatus.Unknown, result.Status);
        await environment.AssertNoPublicationMutationAsync();
        AnalysisJobPersistenceRow jobRow = await environment.ReadJobRowAsync(
            job.Job.JobId);
        Assert.Equal(AnalysisJobState.Running, jobRow.JobState);
        AnalysisJobStoreDiagnostic diagnostic =
            Assert.Single(diagnostics.Reports);
        Assert.True(diagnostic.WriteStarted);
        Assert.False(diagnostic.CommitStarted);
        Assert.NotNull(diagnostic.Failure);
    }

    [Theory]
    [InlineData(TransactionFaultMode.BeforeCommit, false)]
    [InlineData(TransactionFaultMode.AfterCommit, true)]
    public async Task Transaction_callback_failures_preserve_truthful_commit_state(
        TransactionFaultMode faultMode,
        bool expectCommittedRows)
    {
        var fault = new TransactionFaultInterceptor();
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken,
                fault);
        JobSeed job = await environment.AddRunningJobAsync(
            $"transaction-{faultMode}",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest request =
            environment.CreatePublicationRequest(job);
        var diagnostics = new CapturingDiagnosticSink();
        EfAnalysisJobStore store = environment.CreateStore(diagnostics);
        fault.Mode = faultMode;

        AnalysisArtifactPublishResult result =
            await store.PublishAndCompleteAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactPublishStatus.Unknown, result.Status);
        Assert.Equal("analysis.job.commit_unknown", result.ReasonCode);
        RowCounts counts = await environment.ReadCountsAsync();
        Assert.Equal(expectCommittedRows ? 1 : 0, counts.Artifacts);
        Assert.Equal(expectCommittedRows ? 1 : 0, counts.Publications);
        Assert.Equal(expectCommittedRows ? 1 : 0, counts.Selections);
        Assert.Equal(expectCommittedRows ? 1 : 0, counts.Transitions);
        Assert.Equal(expectCommittedRows ? 1 : 0, counts.Acknowledgements);
        AnalysisJobStoreDiagnostic diagnostic =
            Assert.Single(diagnostics.Reports);
        Assert.True(diagnostic.WriteStarted);
        Assert.True(diagnostic.CommitStarted);
        Assert.Equal("analysis.job.commit_unknown", diagnostic.ReasonCode);
        Assert.NotNull(diagnostic.Failure);
        if (expectCommittedRows)
        {
            fault.Mode = TransactionFaultMode.None;
            AnalysisArtifactPublishResult replay =
                await store.PublishAndCompleteAsync(
                    request,
                    TestContext.Current.CancellationToken);
            Assert.Equal(
                AnalysisArtifactPublishStatus.Replayed,
                replay.Status);
            Assert.Equal(counts, await environment.ReadCountsAsync());
        }
    }

    [Fact]
    public async Task Cleanup_failure_after_commit_never_reports_success()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "cleanup-failure",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRequest request =
            environment.CreatePublicationRequest(job);
        var diagnostics = new CapturingDiagnosticSink();

        AnalysisArtifactPublishResult result =
            await environment.CreateStore(
                    diagnostics,
                    afterContextDispose: () =>
                        throw new IOException("test.context_dispose_failure"))
                .PublishAndCompleteAsync(
                    request,
                    TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactPublishStatus.Unknown, result.Status);
        RowCounts counts = await environment.ReadCountsAsync();
        Assert.Equal(1, counts.Artifacts);
        Assert.Equal(1, counts.Publications);
        Assert.Equal(1, counts.Selections);
        Assert.Equal(1, counts.Acknowledgements);
        AnalysisJobStoreDiagnostic diagnostic =
            Assert.Single(diagnostics.Reports);
        Assert.True(diagnostic.WriteStarted);
        Assert.True(diagnostic.CommitStarted);
        Assert.NotNull(diagnostic.Failure);
    }

    [Fact]
    public async Task Original_job_only_acknowledgement_keeps_publication_null()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed existing = await environment.AddRunningJobAsync(
            "job-only-existing",
            TestContext.Current.CancellationToken);
        AnalysisJobRequest request = AnalysisJobRequest.Create(
            Guid.NewGuid(),
            existing.Snapshot.Request.Intent,
            AnalysisRequestMode.NewRequestOnly,
            retryOfJobId: null,
            EvaluationAtUtc);
        var authorized = new AnalysisAuthorizedJobRequest(
            request,
            environment.Authorization,
            environment.Generation);

        AnalysisJobRequestResult result =
            await environment.CreateStore().AcceptRequestAsync(
                authorized,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisJobRequestStatus.Created, result.Status);
        AnalysisJobAcknowledgementPersistenceRow acknowledgement =
            await environment.ReadAcknowledgementAsync(request.RequestId);
        Assert.Null(acknowledgement.PublicationJson);
        Assert.Null(acknowledgement.PublicationUtf8Bytes);
        Assert.Null(acknowledgement.PublicationSha256);
    }

    [Fact]
    public async Task Published_read_returns_exact_fresh_publication_without_writes()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "published-read",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(publication);
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactReadResult result =
            await environment.CreateStore().FindPublishedAsync(
                lookup,
                TestContext.Current.CancellationToken);
        AnalysisArtifactReadResult repeated =
            await environment.CreateStore().FindPublishedAsync(
                lookup,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactAccessReadStatus.Found, result.Status);
        AnalysisArtifactPublicationRecord read =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                result.Publication);
        Assert.Equal(publication.Key.Fingerprint, read.Key.Fingerprint);
        Assert.Equal(
            publication.Artifact.ArtifactId,
            read.Artifact.ArtifactId);
        Assert.Equal(publication.CreatorJobId, read.CreatorJobId);
        Assert.Equal(
            publication.Artifact.PayloadSha256,
            read.Artifact.PayloadSha256);
        Assert.Equal(
            publication.ManualStateFingerprint,
            read.ManualStateFingerprint);
        Assert.Null(result.ReasonCode);
        Assert.Equal(AnalysisArtifactAccessReadStatus.Found, repeated.Status);
        AnalysisArtifactPublicationRecord reread =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                repeated.Publication);
        Assert.Equal(read.Key.Fingerprint, reread.Key.Fingerprint);
        Assert.Equal(read.Artifact.ArtifactId, reread.Artifact.ArtifactId);
        Assert.Equal(read.CreatorJobId, reread.CreatorJobId);
        Assert.Equal(read.Artifact.PayloadSha256, reread.Artifact.PayloadSha256);
        Assert.Equal(
            read.ManualStateFingerprint,
            reread.ManualStateFingerprint);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Fact]
    public async Task Published_read_requires_current_grant_after_creator_grant_revocation()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed creatorJob = await environment.AddRunningJobAsync(
            "published-read-creator",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                creatorJob,
                TestContext.Current.CancellationToken);
        AnalysisGrantValidationRequest callerAuthorization =
            await environment.CreateAdditionalAuthorizationAsync(
                environment.Target);
        Guid creatorGrantId = environment.Authorization.GrantId;
        Assert.NotEqual(creatorGrantId, callerAuthorization.GrantId);
        await environment.MutateAuthorizationAsync("grant-revoked");
        AnalysisAuthorizedArtifactLookupRequest currentLookup =
            environment.CreateLookupRequest(
                publication,
                callerAuthorization);
        AnalysisAuthorizedArtifactLookupRequest creatorLookup =
            environment.CreateLookupRequest(publication);
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactReadResult currentResult =
            await environment.CreateStore().FindPublishedAsync(
                currentLookup,
                TestContext.Current.CancellationToken);
        AnalysisArtifactReadResult creatorResult =
            await environment.CreateStore().FindPublishedAsync(
                creatorLookup,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            AnalysisArtifactAccessReadStatus.Found,
            currentResult.Status);
        Assert.Equal(
            AnalysisArtifactAccessReadStatus.Unauthorized,
            creatorResult.Status);
        Assert.Equal(
            creatorJob.Job.JobId,
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                currentResult.Publication).CreatorJobId);
        Assert.Null(creatorResult.Publication);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Fact]
    public async Task Published_read_missing_tuple_is_not_found()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "published-read-missing",
            TestContext.Current.CancellationToken);
        AnalysisArtifact absentArtifact = environment.CreateArtifact(
            job,
            artifactId: Guid.NewGuid(),
            payload: Payload(
                ("image", ExtensionRule, ExtensionExplanation)));
        AnalysisArtifactPublicationKey absentKey =
            AnalysisArtifactPublicationKey.From(absentArtifact);
        var request = new AnalysisAuthorizedArtifactLookupRequest(
            absentKey,
            environment.Authorization,
            environment.Generation,
            environment.ManualFingerprint);
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactReadResult result =
            await environment.CreateStore().FindPublishedAsync(
                request,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactAccessReadStatus.NotFound, result.Status);
        Assert.Null(result.Publication);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Theory]
    [InlineData(FixtureModel.NoArtifact)]
    [InlineData(FixtureModel.ArtifactOnly)]
    [InlineData(FixtureModel.NoJob)]
    public async Task Published_read_missing_models_are_unknown(
        FixtureModel readModel)
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            $"published-read-model-{readModel}",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(publication);
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactReadResult result =
            await environment.CreateStoreWithModel(readModel)
                .FindPublishedAsync(
                    lookup,
                    TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactAccessReadStatus.Unknown, result.Status);
        Assert.Null(result.Publication);
        Assert.Equal(before, await environment.ReadCountsAsync());
        if (readModel == FixtureModel.ArtifactOnly)
        {
            Assert.Contains(
                "manual",
                Assert.IsType<string>(result.ReasonCode),
                StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            Assert.Equal(
                "analysis.artifact.published_read.model_unavailable",
                result.ReasonCode);
        }
    }

    [Fact]
    public async Task
        Published_read_duplicate_rows_are_unknown_for_abnormal_synthetic_schema()
    {
        // This isolated fixture weakens only the two duplicate-preventing
        // indexes needed to exercise the read-side defense. Production and
        // normal test models retain those uniqueness constraints.
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.FullWithDuplicatePublicationTupleRows,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "published-read-duplicate-abnormal-schema",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord duplicate =
            await environment.InsertDuplicatePublicationRowAsync(
                publication,
                TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationPersistenceRow[] rows =
            await environment.ReadAndValidateDuplicatePublicationRowsAsync(
                publication.Key,
                TestContext.Current.CancellationToken);

        Assert.Equal(2, rows.Length);
        Assert.Equal(
            2,
            rows.Select(row => row.ArtifactId).Distinct().Count());
        Assert.Contains(
            rows,
            row => row.ArtifactId == publication.Artifact.ArtifactId);
        Assert.Contains(
            rows,
            row => row.ArtifactId == duplicate.Artifact.ArtifactId);
        Assert.All(
            rows,
            row =>
            {
                Assert.Equal(
                    publication.Key.Fingerprint,
                    row.PublicationKeyFingerprint);
                Assert.Equal(
                    rows[0].IntentFingerprint,
                    row.IntentFingerprint);
                Assert.Equal(
                    rows[0].ArtifactSchemaVersion,
                    row.ArtifactSchemaVersion);
                Assert.Equal(
                    rows[0].ArtifactSchemaKey,
                    row.ArtifactSchemaKey);
                Assert.Equal(rows[0].ArtifactKind, row.ArtifactKind);
                Assert.Equal(
                    rows[0].PayloadSha256,
                    row.PayloadSha256);
                Assert.Equal(
                    rows[0].ParentArtifactIds,
                    row.ParentArtifactIds);
                Assert.Equal(
                    rows[0].SupersedesArtifactId,
                    row.SupersedesArtifactId);
            });
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactReadResult result =
            await environment.CreateStore().FindPublishedAsync(
                environment.CreateLookupRequest(publication),
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactAccessReadStatus.Unknown, result.Status);
        Assert.Equal(
            "analysis.artifact.published_read.tuple_conflict",
            result.ReasonCode);
        Assert.Null(result.Publication);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Fact]
    public async Task Published_read_input_drift_is_stale_with_new_caller_grant()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "published-read-input-drift",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        await environment.SetCurrentMetadataVersionAsync(4);
        AnalysisTargetIdentity current = AnalysisTargetIdentity.Create(
            environment.Target.SpaceId,
            environment.Target.AssetId,
            environment.Target.SourceSha256,
            metadataVersion: 4,
            environment.Target.PageOrderVersion,
            environment.Target.LifecycleVersion);
        AnalysisGrantValidationRequest currentAuthorization =
            await environment.CreateAdditionalAuthorizationAsync(current);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(
                publication,
                currentAuthorization);

        AnalysisArtifactReadResult result =
            await environment.CreateStore().FindPublishedAsync(
                lookup,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactAccessReadStatus.Stale, result.Status);
        Assert.Null(result.Publication);
    }

    [Fact]
    public async Task Published_read_lifecycle_only_change_uses_new_current_authority()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "published-read-lifecycle",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        await environment.SetCurrentLifecycleVersionAsync(2);
        AnalysisTargetIdentity current = AnalysisTargetIdentity.Create(
            environment.Target.SpaceId,
            environment.Target.AssetId,
            environment.Target.SourceSha256,
            environment.Target.MetadataVersion,
            environment.Target.PageOrderVersion,
            lifecycleVersion: 2);
        AnalysisGrantValidationRequest currentAuthorization =
            await environment.CreateAdditionalAuthorizationAsync(current);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(
                publication,
                currentAuthorization);

        AnalysisArtifactReadResult result =
            await environment.CreateStore().FindPublishedAsync(
                lookup,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactAccessReadStatus.Found, result.Status);
        Assert.Equal(
            publication.Artifact.ArtifactId,
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                result.Publication).Artifact.ArtifactId);
    }

    [Theory]
    [InlineData("requested-manual")]
    [InlineData("stored-manual")]
    [InlineData("current-manual")]
    public async Task Published_read_manual_drift_is_stale(
        string drift)
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            $"published-read-manual-{drift}",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        string requestedFingerprint = environment.ManualFingerprint;
        if (drift == "requested-manual")
        {
            requestedFingerprint = environment.EmptyManualFingerprint;
        }
        else if (drift == "stored-manual")
        {
            await environment.ReplaceStoredManualFingerprintAsync(
                publication,
                environment.EmptyManualFingerprint);
        }
        else if (drift == "current-manual")
        {
            await environment.AdvanceManualHeadAsync();
        }
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(
                publication,
                expectedManualStateFingerprint:
                    requestedFingerprint);
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactReadResult result =
            await environment.CreateStore().FindPublishedAsync(
                lookup,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactAccessReadStatus.Stale, result.Status);
        Assert.Null(result.Publication);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Fact]
    public async Task Published_read_known_absent_manual_state_is_found()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: false,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "published-read-empty-manual",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken,
                environment.EmptyManualFingerprint);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(publication);

        AnalysisArtifactReadResult result =
            await environment.CreateStore().FindPublishedAsync(
                lookup,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactAccessReadStatus.Found, result.Status);
        Assert.Equal(
            environment.EmptyManualFingerprint,
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                result.Publication).ManualStateFingerprint);
    }

    [Fact]
    public async Task Published_read_stale_artifact_is_stale()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "published-read-stale",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        await environment.MarkStoredArtifactStaleAsync(publication);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(publication);

        AnalysisArtifactReadResult result =
            await environment.CreateStore().FindPublishedAsync(
                lookup,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactAccessReadStatus.Stale, result.Status);
        Assert.Null(result.Publication);
    }

    [Fact]
    public async Task Published_read_rejects_corrupt_ancestor_with_intact_leaf()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed ancestorJob = await environment.AddRunningJobAsync(
            "published-read-ancestor",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord ancestor =
            await environment.PublishAsync(
                ancestorJob,
                TestContext.Current.CancellationToken);
        JobSeed leafJob = await environment.AddRunningJobAsync(
            "published-read-leaf",
            TestContext.Current.CancellationToken);
        AnalysisArtifact leaf = environment.CreateArtifact(
            leafJob,
            parents: [ancestor.Artifact.ArtifactId]);
        AnalysisArtifactPublicationRecord leafPublication =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                (await environment.CreateStore().PublishAndCompleteAsync(
                    environment.CreatePublicationRequest(
                        leafJob,
                        artifact: leaf),
                    TestContext.Current.CancellationToken)).Publication);
        string leafBytesBefore =
            await environment.ReadArtifactStorageFingerprintAsync(
                leafPublication.Artifact.ArtifactId);
        await environment.CorruptAncestorArtifactHashAsync(
            ancestor.Artifact.ArtifactId);
        string leafBytesAfter =
            await environment.ReadArtifactStorageFingerprintAsync(
                leafPublication.Artifact.ArtifactId);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(leafPublication);

        AnalysisArtifactReadResult result =
            await environment.CreateStore().FindPublishedAsync(
                lookup,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactAccessReadStatus.Unknown, result.Status);
        Assert.Null(result.Publication);
        Assert.Equal(leafBytesBefore, leafBytesAfter);
    }

    [Theory]
    [InlineData("artifact-hash")]
    [InlineData("publication-hash")]
    [InlineData("scalar-only")]
    [InlineData("key-only")]
    [InlineData("creator-selection")]
    [InlineData("manual-revision-hash")]
    [InlineData("historical-target-rebind")]
    public async Task Published_read_corrupt_or_mismatched_rows_are_unknown(
        string corruption)
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            $"published-read-corrupt-{corruption}",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        await environment.CorruptPublishedReadAsync(
            publication,
            corruption);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(publication);
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactReadResult result =
            await environment.CreateStore().FindPublishedAsync(
                lookup,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactAccessReadStatus.Unknown, result.Status);
        Assert.Null(result.Publication);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("source-changed")]
    [InlineData("restore-changed")]
    [InlineData("revocation-changed")]
    [InlineData("lifecycle-changed")]
    [InlineData("expired")]
    public async Task Published_read_rejects_invalid_current_authority(
        string authorityCase)
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            $"published-read-authority-{authorityCase}",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(publication);
        if (authorityCase == "revoked")
        {
            await environment.MutateAuthorizationAsync("grant-revoked");
        }
        else if (authorityCase == "source-changed")
        {
            await environment.MutateAuthorizationAsync("source-generation");
        }
        else if (authorityCase == "restore-changed")
        {
            await environment.MutateAuthorizationAsync("restore-generation");
        }
        else if (authorityCase == "revocation-changed")
        {
            await environment.MutateAuthorizationAsync("revocation-generation");
        }
        else if (authorityCase == "lifecycle-changed")
        {
            await environment.SetCurrentLifecycleVersionAsync(2);
        }
        EfAnalysisJobStore store = authorityCase == "expired"
            ? environment.CreateStoreAt(ScopeExpiresAtUtc)
            : environment.CreateStore();

        AnalysisArtifactReadResult result =
            await store.FindPublishedAsync(
                lookup,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            AnalysisArtifactAccessReadStatus.Unauthorized,
            result.Status);
        Assert.Null(result.Publication);
    }

    [Theory]
    [InlineData("asset")]
    [InlineData("locator")]
    [InlineData("capability")]
    public async Task Published_read_rejects_cross_bound_caller_authority(
        string binding)
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            $"published-read-binding-{binding}",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        AnalysisTargetIdentity requestTarget = binding == "asset"
            ? AnalysisTargetIdentity.Create(
                environment.Target.SpaceId,
                Guid.NewGuid(),
                environment.Target.SourceSha256,
                environment.Target.MetadataVersion,
                environment.Target.PageOrderVersion,
                environment.Target.LifecycleVersion)
            : environment.Target;
        AnalysisLocator requestLocator = binding == "locator"
            ? new AnalysisPageRegionLocator(
                Guid.NewGuid(),
                left: 0,
                top: 0,
                width: 1,
                height: 1)
            : AnalysisWholeAssetLocator.Instance;
        AnalysisCapability requestCapability = binding == "capability"
            ? AnalysisCapability.Ocr
            : AnalysisCapability.MetadataRuleCandidates;
        var mismatchedAuthorization =
            new AnalysisGrantValidationRequest(
                environment.Authorization.GrantId,
                requestTarget,
                requestLocator,
                requestCapability,
                EvaluationAtUtc);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(
                publication,
                mismatchedAuthorization);

        AnalysisArtifactReadResult result =
            await environment.CreateStore().FindPublishedAsync(
                lookup,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            AnalysisArtifactAccessReadStatus.Unauthorized,
            result.Status);
        Assert.Null(result.Publication);
    }

    [Fact]
    public async Task Published_read_rejects_valid_grant_for_another_asset_after_publication_lookup()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "published-read-other-asset",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        (
            AnalysisTargetIdentity otherTarget,
            AnalysisGrantValidationRequest otherAuthorization)
            = await environment.CreateAdditionalAuthorizedTargetAsync(
                TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationKey absentKey =
            PublicationEnvironment.CreateAbsentPublicationKey(otherTarget);
        RowCounts before = await environment.ReadCountsAsync();
        AnalysisArtifactReadResult ownTargetRead =
            await environment.CreateStore().FindPublishedAsync(
                new AnalysisAuthorizedArtifactLookupRequest(
                    absentKey,
                    otherAuthorization,
                    environment.Generation,
                    environment.ManualFingerprint),
                TestContext.Current.CancellationToken);

        AnalysisArtifactReadResult crossTargetRead =
            await environment.CreateStore().FindPublishedAsync(
                environment.CreateLookupRequest(
                    publication,
                    otherAuthorization),
                TestContext.Current.CancellationToken);

        Assert.Equal(
            AnalysisArtifactAccessReadStatus.NotFound,
            ownTargetRead.Status);
        Assert.Equal(
            AnalysisArtifactAccessReadStatus.Unauthorized,
            crossTargetRead.Status);
        Assert.Equal(
            "analysis.artifact.published_read.binding_conflict",
            crossTargetRead.ReasonCode);
        Assert.Null(crossTargetRead.Publication);
        Assert.Equal(
            environment.Target.AssetId,
            publication.Artifact.Intent.AssetId);
        Assert.NotEqual(
            publication.Artifact.Intent.AssetId,
            otherTarget.AssetId);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Fact]
    public async Task Published_read_cancellation_propagates_without_content()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "published-read-cancelled",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(publication);
        RowCounts before = await environment.ReadCountsAsync();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            environment.CreateStore().FindPublishedAsync(
                lookup,
                cancellation.Token));

        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Fact]
    public async Task Published_read_query_fault_is_unknown_without_content()
    {
        var queryFault = new PublishedReadQueryFaultInterceptor();
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken,
                queryFault: queryFault);
        JobSeed job = await environment.AddRunningJobAsync(
            "published-read-query-fault",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(publication);
        RowCounts before = await environment.ReadCountsAsync();
        queryFault.Enabled = true;

        AnalysisArtifactReadResult result =
            await environment.CreateStore().FindPublishedAsync(
                lookup,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactAccessReadStatus.Unknown, result.Status);
        Assert.Null(result.Publication);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Fact]
    public async Task Published_read_expiry_after_work_is_unauthorized()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "published-read-late-expiry",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(publication);
        var clock = new ScriptedTimeProvider(
            CompletedAtUtc,
            CompletedAtUtc,
            ScopeExpiresAtUtc,
            ScopeExpiresAtUtc);
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactReadResult result =
            await environment.CreateStoreWithTimeProvider(clock)
                .FindPublishedAsync(
                    lookup,
                    TestContext.Current.CancellationToken);

        Assert.Equal(
            AnalysisArtifactAccessReadStatus.Unauthorized,
            result.Status);
        Assert.Equal(
            "analysis.artifact.published_read.authority_expired",
            result.ReasonCode);
        Assert.Null(result.Publication);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Fact]
    public async Task Published_read_cleanup_crossing_expiry_is_unauthorized()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "published-read-cleanup-expiry",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(publication);
        var clock = new MutableTimeProvider(CompletedAtUtc);
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactReadResult result =
            await environment.CreateStoreWithTimeProvider(
                    clock,
                    afterContextDispose: () =>
                        clock.Set(ScopeExpiresAtUtc))
                .FindPublishedAsync(
                    lookup,
                    TestContext.Current.CancellationToken);

        Assert.Equal(
            AnalysisArtifactAccessReadStatus.Unauthorized,
            result.Status);
        Assert.Equal(
            "analysis.artifact.published_read.authority_expired",
            result.ReasonCode);
        Assert.Null(result.Publication);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Theory]
    [InlineData("rollback")]
    [InlineData("throw")]
    public async Task Published_read_final_clock_fault_is_unknown(
        string clockFault)
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            $"published-read-clock-{clockFault}",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(publication);
        TimeProvider clock = clockFault == "rollback"
            ? new ScriptedTimeProvider(
                CompletedAtUtc,
                CompletedAtUtc,
                CompletedAtUtc.AddSeconds(2),
                CompletedAtUtc.AddSeconds(1))
            : new ThrowingTimeProvider(
                throwOnCall: 4,
                values: [CompletedAtUtc]);
        var diagnostics = new CapturingDiagnosticSink();
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactReadResult result =
            await environment.CreateStoreWithTimeProvider(
                    clock,
                    diagnostics)
                .FindPublishedAsync(
                lookup,
                TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactAccessReadStatus.Unknown, result.Status);
        Assert.Null(result.Publication);
        Assert.Equal(before, await environment.ReadCountsAsync());
        AnalysisJobStoreDiagnostic diagnostic =
            Assert.Single(diagnostics.Reports);
        AnalysisGrantExecutionDiagnostic failure =
            Assert.IsType<AnalysisGrantExecutionDiagnostic>(
                diagnostic.Failure);
        if (clockFault == "rollback")
        {
            Assert.Equal(
                "analysis.artifact.published_read.clock_invalid",
                result.ReasonCode);
            Assert.Null(failure.PrimaryCause);
        }
        else
        {
            Assert.Equal(
                "analysis.artifact.published_read.unknown",
                result.ReasonCode);
            Assert.IsType<InvalidOperationException>(
                failure.PrimaryCause);
        }
    }

    [Fact]
    public async Task Published_read_cleanup_callback_cancellation_propagates()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "published-read-cleanup-cancel",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(publication);
        using var cancellation = new CancellationTokenSource();
        RowCounts before = await environment.ReadCountsAsync();
        EfAnalysisJobStore store = environment.CreateStore(
            afterContextDispose: cancellation.Cancel);

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            store.FindPublishedAsync(lookup, cancellation.Token));

        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    [Fact]
    public async Task Published_read_cleanup_failure_is_unknown_without_content()
    {
        using PublicationEnvironment environment =
            await PublicationEnvironment.CreateAsync(
                FixtureModel.Full,
                seedManualHead: true,
                TestContext.Current.CancellationToken);
        JobSeed job = await environment.AddRunningJobAsync(
            "published-read-cleanup-failure",
            TestContext.Current.CancellationToken);
        AnalysisArtifactPublicationRecord publication =
            await environment.PublishAsync(
                job,
                TestContext.Current.CancellationToken);
        AnalysisAuthorizedArtifactLookupRequest lookup =
            environment.CreateLookupRequest(publication);
        RowCounts before = await environment.ReadCountsAsync();

        AnalysisArtifactReadResult result =
            await environment.CreateStore(
                    afterContextDispose: () =>
                        throw new IOException(
                            "test.published_read_cleanup_failure"))
                .FindPublishedAsync(
                    lookup,
                    TestContext.Current.CancellationToken);

        Assert.Equal(AnalysisArtifactAccessReadStatus.Unknown, result.Status);
        Assert.Null(result.Publication);
        Assert.Equal(before, await environment.ReadCountsAsync());
    }

    private static string DefaultPayload() =>
        Payload(("image", ExtensionRule, ExtensionExplanation));

    private static string Payload(
        params (string Tag, string RuleKey, string Explanation)[] values) =>
        AnalysisMetadataRulePayload.Serialize(
            values.Select(value =>
                new AnalysisMetadataTagCandidate(
                    value.Tag,
                    value.RuleKey,
                    value.Explanation)));

    public enum FixtureModel
    {
        NoArtifact,
        ArtifactOnly,
        NoJob,
        NoAcknowledgement,
        Full,
        FullWithDuplicatePublicationTupleRows
    }

    public enum TransactionFaultMode
    {
        None,
        BeforeCommit,
        AfterCommit
    }

    private sealed class ArtifactOnlyModelCustomizer(
        ModelCustomizerDependencies dependencies)
        : ModelCustomizer(dependencies)
    {
        public override void Customize(
            ModelBuilder modelBuilder,
            DbContext context)
        {
            base.Customize(modelBuilder, context);
            modelBuilder.ApplyAnalysisArtifactPersistenceConfiguration();
        }
    }

    private sealed class FullModelCustomizer(
        ModelCustomizerDependencies dependencies)
        : ModelCustomizer(dependencies)
    {
        public override void Customize(
            ModelBuilder modelBuilder,
            DbContext context)
        {
            base.Customize(modelBuilder, context);
            modelBuilder.ApplyAnalysisArtifactPersistenceConfiguration();
            modelBuilder.ApplyConfiguration(
                new AnalysisManualHeadPersistenceConfiguration());
            modelBuilder.ApplyConfiguration(
                new AnalysisManualRevisionPersistenceConfiguration());
        }
    }

    private sealed class
        FullWithDuplicatePublicationTupleRowsModelCustomizer(
        ModelCustomizerDependencies dependencies)
        : ModelCustomizer(dependencies)
    {
        public override void Customize(
            ModelBuilder modelBuilder,
            DbContext context)
        {
            base.Customize(modelBuilder, context);
            modelBuilder.ApplyAnalysisArtifactPersistenceConfiguration();
            modelBuilder.ApplyConfiguration(
                new AnalysisManualHeadPersistenceConfiguration());
            modelBuilder.ApplyConfiguration(
                new AnalysisManualRevisionPersistenceConfiguration());
            var publicationRows =
                modelBuilder.Entity<
                    AnalysisArtifactPublicationPersistenceRow>();
            publicationRows
                .HasIndex(item => item.PublicationKeyFingerprint)
                .HasDatabaseName(
                    "IX_analysis_artifact_publications_key_fingerprint")
                .IsUnique(false);
            publicationRows
                .HasIndex(item => new
                {
                    item.IntentFingerprint,
                    item.ArtifactSchemaVersion,
                    item.ArtifactSchemaKey,
                    item.ArtifactKind,
                    item.PayloadSha256,
                    item.ParentArtifactIds
                })
                .HasDatabaseName(
                    "IX_analysis_artifact_publications_tuple_no_supersedes")
                .HasFilter("\"supersedes_artifact_id\" IS NULL")
                .IsUnique(false);
        }
    }

    private sealed class NoJobModelCustomizer(
        ModelCustomizerDependencies dependencies)
        : ModelCustomizer(dependencies)
    {
        public override void Customize(
            ModelBuilder modelBuilder,
            DbContext context)
        {
            base.Customize(modelBuilder, context);
            modelBuilder.Ignore<AnalysisJobAcknowledgementPersistenceRow>();
            modelBuilder.Ignore<AnalysisJobTransitionPersistenceRow>();
            modelBuilder.Ignore<AnalysisJobPersistenceRow>();
        }
    }

    private sealed class NoAcknowledgementModelCustomizer(
        ModelCustomizerDependencies dependencies)
        : ModelCustomizer(dependencies)
    {
        public override void Customize(
            ModelBuilder modelBuilder,
            DbContext context)
        {
            base.Customize(modelBuilder, context);
            modelBuilder.Ignore<AnalysisJobAcknowledgementPersistenceRow>();
        }
    }

    private sealed class PublicationEnvironment : IDisposable
    {
        private readonly TestDirectory _directory;
        private readonly DbContextOptions<MediaDesktopDbContext> _options;
        private readonly string _databasePath;

        private PublicationEnvironment(
            TestDirectory directory,
            DbContextOptions<MediaDesktopDbContext> options,
            string databasePath,
            SpaceId spaceId,
            SpaceContext spaceContext,
            AnalysisGrantSourceGeneration generation,
            AnalysisTargetIdentity target,
            AnalysisGrant grant,
            AnalysisGrantValidationRequest authorization,
            ManualFixture manual)
        {
            _directory = directory;
            _options = options;
            _databasePath = databasePath;
            SpaceId = spaceId;
            SpaceContext = spaceContext;
            Generation = generation;
            Target = target;
            Grant = grant;
            Authorization = authorization;
            Manual = manual;
        }

        internal SpaceId SpaceId { get; }

        internal SpaceContext SpaceContext { get; }

        internal AnalysisGrantSourceGeneration Generation { get; }

        internal AnalysisTargetIdentity Target { get; }

        internal AnalysisGrant Grant { get; }

        internal AnalysisGrantValidationRequest Authorization { get; }

        internal ManualFixture Manual { get; }

        internal AnalysisManualScope ManualScope => Manual.Scope;

        internal string ManualFingerprint => Manual.Fingerprint;

        internal string EmptyManualFingerprint =>
            AnalysisManualStateFingerprint.Compute(
                Manual.Scope,
                head: null);

        internal static async Task<PublicationEnvironment> CreateAsync(
            FixtureModel model,
            bool seedManualHead,
            CancellationToken cancellationToken,
            DbTransactionInterceptor? transactionFault = null,
            DbCommandInterceptor? queryFault = null)
        {
            TestDirectory directory = TestDirectory.Create();
            try
            {
                string databasePath = Path.Combine(
                    directory.Path,
                    "artifact-publication.db");
                var optionsBuilder =
                    new DbContextOptionsBuilder<MediaDesktopDbContext>()
                        .UseSqlite(
                            $"Data Source={databasePath};Pooling=False");
                if (transactionFault is not null)
                {
                    optionsBuilder.AddInterceptors(transactionFault);
                }
                if (queryFault is not null)
                {
                    optionsBuilder.AddInterceptors(queryFault);
                }
                if (model == FixtureModel.ArtifactOnly)
                {
                    optionsBuilder.ReplaceService<
                        IModelCustomizer,
                        ArtifactOnlyModelCustomizer>();
                }
                else if (model == FixtureModel.Full)
                {
                    optionsBuilder.ReplaceService<
                        IModelCustomizer,
                        FullModelCustomizer>();
                }
                else if (model
                    == FixtureModel.FullWithDuplicatePublicationTupleRows)
                {
                    optionsBuilder.ReplaceService<
                        IModelCustomizer,
                        FullWithDuplicatePublicationTupleRowsModelCustomizer>();
                }
                else if (model == FixtureModel.NoJob)
                {
                    optionsBuilder.ReplaceService<
                        IModelCustomizer,
                        NoJobModelCustomizer>();
                }
                else if (model == FixtureModel.NoAcknowledgement)
                {
                    optionsBuilder.ReplaceService<
                        IModelCustomizer,
                        NoAcknowledgementModelCustomizer>();
                }
                DbContextOptions<MediaDesktopDbContext> options =
                    optionsBuilder.Options;
                await using (MediaDesktopDbContext context =
                    new(options))
                {
                    await context.Database.EnsureCreatedAsync(
                        cancellationToken);
                }

                var spaceId = new SpaceId(Guid.NewGuid());
                var rootIdentity = new RootIdentity(
                    volumeSerialNumber: 1,
                    new string('2', 32));
                var dataRoot = new RootIdentitySnapshot(
                    rootIdentity,
                    directory.Path,
                    ancestorIdentities: [],
                    ancestryVerified: true);
                var spaceContext = new SpaceContext(
                    new SpaceDescriptor(
                        spaceId,
                        "Synthetic atomic publication space"),
                    dataRoot,
                    new string('A', 64));
                var generation =
                    new AnalysisGrantSourceGeneration(
                        spaceId.Value,
                        sourceRevision: 7,
                        restoreGeneration: 1,
                        revocationGeneration: 0);
                Guid assetId = Guid.NewGuid();
                string sourceSha =
                    assetId.ToString("N").PadRight(64, 'A');
                var target = AnalysisTargetIdentity.Create(
                    spaceId.Value,
                    assetId,
                    sourceSha,
                    metadataVersion: 3,
                    pageOrderVersion: null,
                    lifecycleVersion: 1);
                var scope = new AnalysisManualScope(
                    spaceId.Value,
                    assetId,
                    AnalysisArtifactKind.MetadataTagCandidates,
                    AnalysisWholeAssetLocator.Instance);
                ManualFixture manual = seedManualHead
                    ? ManualFixture.Create(scope, target)
                    : ManualFixture.Empty(scope);
                AnalysisGrant grant;
                AnalysisGrantValidationRequest authorization;
                await using (MediaDesktopDbContext context =
                    new(options))
                {
                    await SeedAssetAsync(
                        context,
                        assetId,
                        sourceSha,
                        cancellationToken);
                    var consentSource =
                        AnalysisConsentSourceKey.Create(
                            spaceId.Value,
                            AnalysisGrantSourceKind.ExplicitAssetSelection,
                            ApprovalSourceId);
                    AnalysisConsentScope consentScope =
                        AnalysisConsentScope.Create(
                            consentSource,
                            [
                                new AnalysisConsentScopeEntry(
                                    assetId,
                                    AnalysisWholeAssetLocator.Instance)
                            ],
                            [AnalysisCapability.MetadataRuleCandidates],
                            new AnalysisConsentTimePolicy(
                                ScopeStartsAtUtc,
                                ScopeExpiresAtUtc));
                    Guid approvalOperationId = Guid.NewGuid();
                    AnalysisConsentSourceHead head =
                        AnalysisConsentSourceHead.Active(
                            consentScope,
                            authorizationRevision: 1,
                            approvalOperationId,
                            generation,
                            ApprovalAtUtc);
                    AnalysisConsentOperationReceipt receipt =
                        AnalysisConsentOperationReceipt.Confirmed(
                            approvalOperationId,
                            new string('B', 64),
                            priorAuthorizationRevision: 0,
                            consentScope,
                            generation,
                            ApprovalAtUtc);
                    var grantSource = new AnalysisGrantSource(
                        consentSource.Kind,
                        consentSource.SourceId,
                        generation.SourceRevision);
                    grant = AnalysisGrant.Create(
                        Guid.NewGuid(),
                        target,
                        AnalysisWholeAssetLocator.Instance,
                        [AnalysisCapability.MetadataRuleCandidates],
                        grantSource,
                        authorizationRevision: 1,
                        GrantIssuedAtUtc,
                        ScopeExpiresAtUtc.AddMinutes(-30),
                        revocationGeneration: 0);
                    var grantRecord = new AnalysisGrantPersistenceRecord(
                        grant,
                        generation,
                        createdAtUtc: GrantIssuedAtUtc,
                        revokedAtUtc: null,
                        revocationId: null);
                    authorization = new AnalysisGrantValidationRequest(
                        grant.GrantId,
                        target,
                        AnalysisWholeAssetLocator.Instance,
                        AnalysisCapability.MetadataRuleCandidates,
                        EvaluationAtUtc);

                    context.Set<AnalysisSourceGenerationPersistenceRow>().Add(
                        AnalysisGrantPersistenceRowCodec.EncodeGeneration(
                            generation,
                            ScopeStartsAtUtc));
                    context.Set<AnalysisConsentSourceHeadPersistenceRow>().Add(
                        AnalysisConsentSourcePersistenceRowCodec.EncodeHead(
                            head));
                    context.Set<
                        AnalysisConsentSourceOperationPersistenceRow>().Add(
                        AnalysisConsentSourcePersistenceRowCodec
                            .EncodeOperation(receipt));
                    context.Set<AnalysisGrantPersistenceRow>().Add(
                        AnalysisGrantPersistenceRowCodec.Encode(grantRecord));
                    if (seedManualHead)
                    {
                        context.Set<AnalysisManualRevisionPersistenceRow>().Add(
                            AnalysisManualPersistenceRowCodec.EncodeRevision(
                                manual.Revision!));
                        context.Set<AnalysisManualHeadPersistenceRow>().Add(
                            AnalysisManualPersistenceRowCodec.EncodeHead(
                                manual.Head!));
                    }
                    await context.SaveChangesAsync(cancellationToken);
                }

                var environment = new PublicationEnvironment(
                    directory,
                    options,
                    databasePath,
                    spaceId,
                    spaceContext,
                    generation,
                    target,
                    grant,
                    authorization,
                    manual);
                if (model != FixtureModel.NoJob)
                {
                    await environment.AddRunningJobAsync(
                        "primary",
                        cancellationToken);
                }
                return environment;
            }
            catch
            {
                directory.Dispose();
                throw;
            }
        }

        internal EfAnalysisJobStore CreateStore(
            IAnalysisJobStoreDiagnosticSink? diagnostics = null,
            Action? afterContextDispose = null) =>
            new(
                SpaceId,
                diagnostics ?? new CapturingDiagnosticSink(),
                new TestSpaceGate(
                    SpaceContext,
                    CreateContextFactory(),
                    afterContextDispose),
                timeProvider: new FixedTimeProvider(CompletedAtUtc));

        internal EfAnalysisJobStore CreateStoreWithModel(
            FixtureModel model)
        {
            DbContextOptions<MediaDesktopDbContext> options =
                CreateOptions(model, _databasePath);
            var factory = new PublicationContextFactory(options);
            return new(
                SpaceId,
                new CapturingDiagnosticSink(),
                new TestSpaceGate(
                    SpaceContext,
                    factory,
                    afterContextDispose: null),
                timeProvider: new FixedTimeProvider(CompletedAtUtc));
        }

        internal async Task<JobSeed> AddRunningJobAsync(
            string purpose,
            CancellationToken cancellationToken)
        {
            JobSeed seed = CreateUnpersistedJob(purpose);
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync(
                    cancellationToken);
            context.Set<AnalysisJobPersistenceRow>().Add(
                AnalysisJobPersistenceRowCodec.Encode(seed.Snapshot));
            await context.SaveChangesAsync(cancellationToken);
            return seed;
        }

        internal JobSeed CreateUnpersistedJob(string purpose)
        {
            var intent = AnalysisIntentIdentity.Create(
                Target,
                AnalysisMetadataRuleProcessor.ProcessorIdentity,
                AnalysisWholeAssetLocator.Instance,
                new string('C', 64));
            AnalysisJobRequest request = AnalysisJobRequest.Create(
                Guid.NewGuid(),
                intent,
                AnalysisRequestMode.NewRequestOnly,
                retryOfJobId: null,
                RequestedAtUtc);
            var authorization = new AnalysisAuthorizedJobRequest(
                request,
                Authorization,
                Generation);
            var claim = new AnalysisJobClaim(
                Guid.NewGuid(),
                Guid.NewGuid(),
                ClaimedAtUtc,
                ClaimExpiresAtUtc);
            AnalysisJob job = AnalysisJob.Restore(
                Guid.NewGuid(),
                intent,
                AnalysisJobState.Running,
                revision: 2,
                attempt: 1,
                claim,
                artifactId: null,
                reasonCode: null,
                createdAtUtc: RequestedAtUtc,
                updatedAtUtc: RunningAtUtc);
            var snapshot = new AnalysisJobSnapshot(
                request,
                job,
                authorization.Binding,
                authorization.EffectFingerprint);
            return new JobSeed(
                $"{purpose}-{job.JobId:N}",
                snapshot,
                claim);
        }

        internal AnalysisArtifact CreateArtifact(
            JobSeed job,
            Guid? artifactId = null,
            string? payload = null,
            IReadOnlyList<Guid>? parents = null,
            Guid? supersedes = null)
        {
            var draft = new AnalysisArtifactDraft(
                AnalysisMetadataRulePayload.SchemaVersion,
                AnalysisMetadataRulePayload.SchemaKey,
                AnalysisArtifactKind.MetadataTagCandidates,
                payload ?? DefaultPayload(),
                parents ?? [],
                supersedes);
            return AnalysisArtifact.Create(
                artifactId ?? Guid.NewGuid(),
                job.Job.JobId,
                job.Snapshot.Request.Intent,
                draft,
                ArtifactGeneratedAtUtc);
        }

        internal AnalysisArtifactPublicationRequest CreatePublicationRequest(
            JobSeed job,
            Guid? artifactId = null,
            string? payload = null,
            IReadOnlyList<Guid>? parents = null,
            Guid? supersedes = null,
            Guid? transitionId = null,
            string? expectedManualStateFingerprint = null,
            AnalysisArtifact? artifact = null)
        {
            AnalysisArtifact selectedArtifact = artifact
                ?? CreateArtifact(
                    job,
                    artifactId,
                    payload,
                    parents,
                    supersedes);
            var transition = new AnalysisJobTransition(
                transitionId ?? Guid.NewGuid(),
                job.Job.JobId,
                job.Job.Revision,
                AnalysisJobTransitionKind.Complete,
                CompletedAtUtc,
                ClaimOwnerId: job.Claim.OwnerId,
                OwnershipToken: job.Claim.OwnershipToken);
            return new AnalysisArtifactPublicationRequest(
                selectedArtifact,
                transition,
                Authorization,
                Generation,
                expectedManualStateFingerprint ?? ManualFingerprint);
        }

        internal async Task<AnalysisArtifactPublicationRecord> PublishAsync(
            JobSeed job,
            CancellationToken cancellationToken,
            string? expectedManualStateFingerprint = null)
        {
            AnalysisArtifactPublishResult result =
                await CreateStore().PublishAndCompleteAsync(
                    CreatePublicationRequest(
                        job,
                        expectedManualStateFingerprint:
                            expectedManualStateFingerprint),
                    cancellationToken);
            Assert.True(
                result.Status
                    is AnalysisArtifactPublishStatus.PublishedAndCompleted
                    or AnalysisArtifactPublishStatus.ExistingSameTuple);
            return Assert.IsType<AnalysisArtifactPublicationRecord>(
                result.Publication);
        }

        internal async Task<AnalysisArtifactPublicationRecord>
            InsertDuplicatePublicationRowAsync(
                AnalysisArtifactPublicationRecord publication,
                CancellationToken cancellationToken)
        {
            var draft = new AnalysisArtifactDraft(
                publication.Artifact.SchemaVersion,
                publication.Artifact.SchemaKey,
                publication.Artifact.Kind,
                publication.Artifact.CanonicalPayloadJson,
                publication.Artifact.ParentArtifactIds,
                publication.Artifact.SupersedesArtifactId);
            AnalysisArtifact duplicateArtifact = AnalysisArtifact.Create(
                Guid.NewGuid(),
                publication.CreatorJobId,
                publication.Artifact.Intent,
                draft,
                publication.Artifact.GeneratedAtUtc);
            var duplicatePublication =
                new AnalysisArtifactPublicationRecord(
                    duplicateArtifact,
                    publication.ManualStateFingerprint,
                    publication.PublishedAtUtc);
            AnalysisArtifactPersistenceRow artifactRow =
                AnalysisArtifactPersistenceRowCodec.Encode(
                    duplicateArtifact,
                    Target);
            AnalysisArtifactPublicationPersistenceRow publicationRow =
                AnalysisArtifactPersistenceRowCodec.Encode(
                    duplicatePublication);
            _ = AnalysisArtifactPersistenceRowCodec.Decode(artifactRow);
            _ = AnalysisArtifactPersistenceRowCodec.DecodePublication(
                publicationRow,
                duplicateArtifact);
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync(
                    cancellationToken);
            context.Set<AnalysisArtifactPersistenceRow>().Add(artifactRow);
            context.Set<AnalysisArtifactPublicationPersistenceRow>().Add(
                publicationRow);
            await context.SaveChangesAsync(cancellationToken);
            return duplicatePublication;
        }

        internal AnalysisAuthorizedArtifactLookupRequest CreateLookupRequest(
            AnalysisArtifactPublicationRecord publication,
            AnalysisGrantValidationRequest? callerAuthorization = null,
            string? expectedManualStateFingerprint = null) =>
            new(
                publication.Key,
                callerAuthorization ?? Authorization,
                Generation,
                expectedManualStateFingerprint ?? ManualFingerprint);

        internal async Task<AnalysisGrantValidationRequest>
            CreateAdditionalAuthorizationAsync(
                AnalysisTargetIdentity target)
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            var source = AnalysisConsentSourceKey.Create(
                SpaceId.Value,
                AnalysisGrantSourceKind.ExplicitAssetSelection,
                $"{ApprovalSourceId}-{Guid.NewGuid():N}");
            AnalysisConsentScope scope = AnalysisConsentScope.Create(
                source,
                [
                    new AnalysisConsentScopeEntry(
                        target.AssetId,
                        AnalysisWholeAssetLocator.Instance)
                ],
                [AnalysisCapability.MetadataRuleCandidates],
                new AnalysisConsentTimePolicy(
                    ScopeStartsAtUtc,
                    ScopeExpiresAtUtc));
            Guid approvalOperationId = Guid.NewGuid();
            AnalysisConsentSourceHead head =
                AnalysisConsentSourceHead.Active(
                    scope,
                    authorizationRevision: 1,
                    approvalOperationId,
                    Generation,
                    ApprovalAtUtc);
            AnalysisConsentOperationReceipt receipt =
                AnalysisConsentOperationReceipt.Confirmed(
                    approvalOperationId,
                    new string('E', 64),
                    priorAuthorizationRevision: 0,
                    scope,
                    Generation,
                    ApprovalAtUtc);
            var grant = AnalysisGrant.Create(
                Guid.NewGuid(),
                target,
                AnalysisWholeAssetLocator.Instance,
                [AnalysisCapability.MetadataRuleCandidates],
                new AnalysisGrantSource(
                    source.Kind,
                    source.SourceId,
                    Generation.SourceRevision),
                authorizationRevision: 1,
                GrantIssuedAtUtc,
                ScopeExpiresAtUtc.AddMinutes(-30),
                revocationGeneration: 0);
            var grantRecord = new AnalysisGrantPersistenceRecord(
                grant,
                Generation,
                GrantIssuedAtUtc,
                revokedAtUtc: null,
                revocationId: null);
            context.Set<AnalysisConsentSourceHeadPersistenceRow>().Add(
                AnalysisConsentSourcePersistenceRowCodec.EncodeHead(head));
            context.Set<AnalysisConsentSourceOperationPersistenceRow>().Add(
                AnalysisConsentSourcePersistenceRowCodec.EncodeOperation(
                    receipt));
            context.Set<AnalysisGrantPersistenceRow>().Add(
                AnalysisGrantPersistenceRowCodec.Encode(grantRecord));
            await context.SaveChangesAsync();
            return new AnalysisGrantValidationRequest(
                grant.GrantId,
                target,
                AnalysisWholeAssetLocator.Instance,
                AnalysisCapability.MetadataRuleCandidates,
                EvaluationAtUtc);
        }

        internal async Task<(
            AnalysisTargetIdentity Target,
            AnalysisGrantValidationRequest Authorization)>
            CreateAdditionalAuthorizedTargetAsync(
                CancellationToken cancellationToken)
        {
            Guid assetId = Guid.NewGuid();
            string sourceSha =
                assetId.ToString("N").PadRight(64, 'B');
            await using (MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync(
                    cancellationToken))
            {
                await SeedAssetAsync(
                    context,
                    assetId,
                    sourceSha,
                    cancellationToken);
            }
            AnalysisTargetIdentity target = AnalysisTargetIdentity.Create(
                SpaceId.Value,
                assetId,
                sourceSha,
                metadataVersion: 3,
                pageOrderVersion: null,
                lifecycleVersion: 1);
            AnalysisGrantValidationRequest authorization =
                await CreateAdditionalAuthorizationAsync(target);
            return (target, authorization);
        }

        internal static AnalysisArtifactPublicationKey
            CreateAbsentPublicationKey(AnalysisTargetIdentity target)
        {
            AnalysisIntentIdentity intent = AnalysisIntentIdentity.Create(
                target,
                AnalysisMetadataRuleProcessor.ProcessorIdentity,
                AnalysisWholeAssetLocator.Instance,
                new string('D', 64));
            var draft = new AnalysisArtifactDraft(
                AnalysisMetadataRulePayload.SchemaVersion,
                AnalysisMetadataRulePayload.SchemaKey,
                AnalysisArtifactKind.MetadataTagCandidates,
                DefaultPayload(),
                parentArtifactIds: []);
            AnalysisArtifact artifact = AnalysisArtifact.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                intent,
                draft,
                ArtifactGeneratedAtUtc);
            return AnalysisArtifactPublicationKey.From(artifact);
        }

        internal async Task SetCurrentMetadataVersionAsync(
            long metadataVersion)
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE media_assets
                SET metadata_version = {metadataVersion}
                WHERE id = {Target.AssetId}
                """);
        }

        internal async Task SetCurrentLifecycleVersionAsync(
            long lifecycleVersion)
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE media_assets
                SET lifecycle_version = {lifecycleVersion}
                WHERE id = {Target.AssetId}
                """);
        }

        internal async Task ReplaceStoredManualFingerprintAsync(
            AnalysisArtifactPublicationRecord publication,
            string manualFingerprint)
        {
            var replacement = new AnalysisArtifactPublicationRecord(
                publication.Artifact,
                manualFingerprint,
                publication.PublishedAtUtc);
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            AnalysisArtifactPublicationPersistenceRow row =
                await context.Set<
                    AnalysisArtifactPublicationPersistenceRow>()
                    .SingleAsync(value =>
                        value.ArtifactId
                            == publication.Artifact.ArtifactId);
            context.Entry(row).CurrentValues.SetValues(
                AnalysisArtifactPersistenceRowCodec.Encode(replacement));
            await context.SaveChangesAsync();
        }

        internal async Task AdvanceManualHeadAsync()
        {
            AnalysisManualRevision original =
                Manual.Revision
                ?? throw new InvalidOperationException(
                    "The fixture has no manual revision.");
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            AnalysisManualRevision next =
                AnalysisManualRevision.Create(
                    Guid.NewGuid(),
                    Manual.Scope,
                    Target,
                    AnalysisManualRevisionKind.Confirmation,
                    revision: 2,
                    AnalysisMetadataManualValue.Serialize("changed"),
                    supersedesRevisionId: original.RevisionId,
                    excludesMachineResult: false,
                    ManualRevisionAtUtc.AddMinutes(1));
            AnalysisManualHead head = new(
                Manual.Scope,
                revision: 2,
                next.RevisionId);
            AnalysisManualHeadPersistenceRow headRow =
                await context.Set<AnalysisManualHeadPersistenceRow>()
                    .SingleAsync(row =>
                        row.SpaceId == Manual.Scope.SpaceId
                        && row.AssetId == Manual.Scope.AssetId);
            context.Set<AnalysisManualRevisionPersistenceRow>().Add(
                AnalysisManualPersistenceRowCodec.EncodeRevision(next));
            context.Entry(headRow).CurrentValues.SetValues(
                AnalysisManualPersistenceRowCodec.EncodeHead(head));
            await context.SaveChangesAsync();
        }

        internal async Task MarkStoredArtifactStaleAsync(
            AnalysisArtifactPublicationRecord publication)
        {
            AnalysisArtifact stale = publication.Artifact.MarkStale(
                "test.published_read.stale",
                publication.PublishedAtUtc.AddSeconds(1));
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            AnalysisArtifactPersistenceRow row =
                await context.Set<AnalysisArtifactPersistenceRow>()
                    .SingleAsync(value =>
                        value.ArtifactId
                            == publication.Artifact.ArtifactId);
            context.Entry(row).CurrentValues.SetValues(
                AnalysisArtifactPersistenceRowCodec.Encode(stale, Target));
            await context.SaveChangesAsync();
        }

        internal async Task CorruptPublishedReadAsync(
            AnalysisArtifactPublicationRecord publication,
            string corruption)
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            if (corruption == "artifact-hash")
            {
                AnalysisArtifactPersistenceRow row =
                    await context.Set<AnalysisArtifactPersistenceRow>()
                        .SingleAsync(value =>
                            value.ArtifactId
                                == publication.Artifact.ArtifactId);
                row.RecordSha256 = new string('0', 64);
            }
            else if (corruption == "publication-hash")
            {
                AnalysisArtifactPublicationPersistenceRow row =
                    await context.Set<
                        AnalysisArtifactPublicationPersistenceRow>()
                        .SingleAsync(value =>
                            value.ArtifactId
                                == publication.Artifact.ArtifactId);
                row.RecordSha256 = new string('0', 64);
            }
            else if (corruption == "scalar-only")
            {
                AnalysisArtifactPublicationPersistenceRow row =
                    await context.Set<
                        AnalysisArtifactPublicationPersistenceRow>()
                        .SingleAsync(value =>
                            value.ArtifactId
                                == publication.Artifact.ArtifactId);
                row.PayloadSha256 = new string('F', 64);
            }
            else if (corruption == "key-only")
            {
                AnalysisArtifactPublicationPersistenceRow row =
                    await context.Set<
                        AnalysisArtifactPublicationPersistenceRow>()
                        .SingleAsync(value =>
                            value.ArtifactId
                                == publication.Artifact.ArtifactId);
                row.PublicationKeyFingerprint = new string('0', 64);
            }
            else if (corruption == "creator-selection")
            {
                AnalysisArtifactSelectionPersistenceRow selection =
                    await context.Set<
                        AnalysisArtifactSelectionPersistenceRow>()
                        .SingleAsync(value =>
                            value.JobId == publication.CreatorJobId);
                context.Set<AnalysisArtifactSelectionPersistenceRow>()
                    .Remove(selection);
            }
            else if (corruption == "manual-revision-hash")
            {
                AnalysisManualRevisionPersistenceRow row =
                    await context.Set<AnalysisManualRevisionPersistenceRow>()
                        .SingleAsync(value =>
                            value.RevisionId
                                == Manual.Revision!.RevisionId);
                row.RecordSha256 = new string('0', 64);
            }
            else if (corruption == "historical-target-rebind")
            {
                AnalysisArtifactPersistenceRow row =
                    await context.Set<AnalysisArtifactPersistenceRow>()
                        .SingleAsync(value =>
                            value.ArtifactId
                                == publication.Artifact.ArtifactId);
                AnalysisTargetIdentity reboundTarget =
                    AnalysisTargetIdentity.Create(
                        Target.SpaceId,
                        Target.AssetId,
                        Target.SourceSha256,
                        Target.MetadataVersion,
                        Target.PageOrderVersion,
                        checked(Target.LifecycleVersion + 1));
                context.Entry(row).CurrentValues.SetValues(
                    AnalysisArtifactPersistenceRowCodec.Encode(
                        publication.Artifact,
                        reboundTarget));
            }
            else
            {
                throw new ArgumentOutOfRangeException(nameof(corruption));
            }
            await context.SaveChangesAsync();
        }

        internal async Task CorruptAncestorArtifactHashAsync(
            Guid ancestorArtifactId)
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            AnalysisArtifactPersistenceRow row =
                await context.Set<AnalysisArtifactPersistenceRow>()
                    .SingleAsync(value =>
                        value.ArtifactId == ancestorArtifactId);
            row.RecordSha256 = new string('0', 64);
            await context.SaveChangesAsync();
        }

        internal EfAnalysisJobStore CreateStoreAt(DateTimeOffset utcNow) =>
            new(
                SpaceId,
                new CapturingDiagnosticSink(),
                new TestSpaceGate(
                    SpaceContext,
                    CreateContextFactory(),
                    afterContextDispose: null),
                timeProvider: new FixedTimeProvider(utcNow));

        internal EfAnalysisJobStore CreateStoreWithTimeProvider(
            TimeProvider timeProvider,
            IAnalysisJobStoreDiagnosticSink? diagnostics = null,
            Action? afterContextDispose = null) =>
            new(
                SpaceId,
                diagnostics ?? new CapturingDiagnosticSink(),
                new TestSpaceGate(
                    SpaceContext,
                    CreateContextFactory(),
                    afterContextDispose),
                timeProvider: timeProvider);

        internal async Task MutateJobAsync(
            JobSeed seed,
            string mutation)
        {
            AnalysisJob current = seed.Job;
            AnalysisJob changed = mutation switch
            {
                "revision" => AnalysisJob.Restore(
                    current.JobId,
                    current.Intent,
                    AnalysisJobState.Running,
                    revision: 3,
                    current.Attempt,
                    seed.Claim,
                    artifactId: null,
                    reasonCode: current.ReasonCode,
                    current.CreatedAtUtc,
                    current.UpdatedAtUtc),
                "state" => AnalysisJob.Restore(
                    current.JobId,
                    current.Intent,
                    AnalysisJobState.Claimed,
                    current.Revision,
                    current.Attempt,
                    seed.Claim,
                    artifactId: null,
                    reasonCode: null,
                    current.CreatedAtUtc,
                    current.UpdatedAtUtc),
                "claim-owner" => AnalysisJob.Restore(
                    current.JobId,
                    current.Intent,
                    AnalysisJobState.Running,
                    current.Revision,
                    current.Attempt,
                    new AnalysisJobClaim(
                        Guid.NewGuid(),
                        seed.Claim.OwnershipToken,
                        seed.Claim.ClaimedAtUtc,
                        ClaimExpiresAtUtc),
                    artifactId: null,
                    reasonCode: null,
                    current.CreatedAtUtc,
                    current.UpdatedAtUtc),
                "lease-expired" => AnalysisJob.Restore(
                    current.JobId,
                    current.Intent,
                    AnalysisJobState.Running,
                    current.Revision,
                    current.Attempt,
                    new AnalysisJobClaim(
                        seed.Claim.OwnerId,
                        seed.Claim.OwnershipToken,
                        seed.Claim.ClaimedAtUtc,
                        CompletedAtUtc),
                    artifactId: null,
                    reasonCode: null,
                    current.CreatedAtUtc,
                    current.UpdatedAtUtc),
                _ => throw new ArgumentOutOfRangeException(nameof(mutation))
            };
            var snapshot = new AnalysisJobSnapshot(
                seed.Snapshot.Request,
                changed,
                seed.Snapshot.Authorization,
                seed.Snapshot.AuthorizedEffectFingerprint);
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            AnalysisJobPersistenceRow existing =
                await context.AnalysisJobs.SingleAsync(row =>
                    row.JobId == seed.Job.JobId);
            context.Entry(existing).CurrentValues.SetValues(
                AnalysisJobPersistenceRowCodec.Encode(snapshot));
            await context.SaveChangesAsync();
        }

        internal async Task MutateAuthorizationAsync(string mutation)
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            if (mutation is "source-generation"
                or "restore-generation"
                or "revocation-generation")
            {
                AnalysisSourceGenerationPersistenceRow current =
                    await context.Set<AnalysisSourceGenerationPersistenceRow>()
                        .SingleAsync(row => row.SpaceId == SpaceId.Value);
                var next = new AnalysisGrantSourceGeneration(
                    SpaceId.Value,
                    mutation == "source-generation"
                        ? checked(current.SourceRevision + 1)
                        : current.SourceRevision,
                    mutation == "restore-generation"
                        ? checked(current.RestoreGeneration + 1)
                        : current.RestoreGeneration,
                    mutation == "revocation-generation"
                        ? checked(current.RevocationGeneration + 1)
                        : current.RevocationGeneration);
                context.Entry(current).CurrentValues.SetValues(
                    AnalysisGrantPersistenceRowCodec.EncodeGeneration(
                        next,
                        current.UpdatedAtUtc.AddSeconds(1)));
            }
            else if (mutation == "current-target")
            {
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE media_assets
                    SET metadata_version = {4}
                    WHERE id = {Target.AssetId}
                    """);
            }
            else if (mutation == "grant-revoked")
            {
                AnalysisGrantPersistenceRow row =
                    await context.Set<AnalysisGrantPersistenceRow>()
                        .SingleAsync(value =>
                            value.SpaceId == SpaceId.Value
                            && value.GrantId == Grant.GrantId);
                AnalysisGrantPersistenceRecord current =
                    AnalysisGrantPersistenceRowCodec.Decode(row);
                var revoked = new AnalysisGrantPersistenceRecord(
                    current.Grant,
                    current.SourceGeneration,
                    current.CreatedAtUtc,
                    EvaluationAtUtc,
                    Guid.NewGuid());
                context.Entry(row).CurrentValues.SetValues(
                    AnalysisGrantPersistenceRowCodec.Encode(revoked));
            }
            else
            {
                throw new ArgumentOutOfRangeException(nameof(mutation));
            }
            await context.SaveChangesAsync();
        }

        internal async Task InsertConflictingArtifactRowAsync(
            JobSeed job,
            Guid artifactId,
            CancellationToken cancellationToken)
        {
            AnalysisIntentIdentity otherIntent =
                AnalysisIntentIdentity.Create(
                    Target,
                    AnalysisMetadataRuleProcessor.ProcessorIdentity,
                    AnalysisWholeAssetLocator.Instance,
                    new string('D', 64));
            var draft = new AnalysisArtifactDraft(
                AnalysisMetadataRulePayload.SchemaVersion,
                AnalysisMetadataRulePayload.SchemaKey,
                AnalysisArtifactKind.MetadataTagCandidates,
                Payload(("other", AuthorRule, AuthorExplanation)),
                parentArtifactIds: []);
            AnalysisArtifact other = AnalysisArtifact.Create(
                artifactId,
                job.Job.JobId,
                otherIntent,
                draft,
                ArtifactGeneratedAtUtc);
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync(
                    cancellationToken);
            context.Set<AnalysisArtifactPersistenceRow>().Add(
                AnalysisArtifactPersistenceRowCodec.Encode(
                    other,
                    Target));
            await context.SaveChangesAsync(cancellationToken);
        }

        internal async Task CreateStoredCycleAsync(
            AnalysisArtifact firstArtifact,
            Guid secondArtifactId)
        {
            var draft = new AnalysisArtifactDraft(
                firstArtifact.SchemaVersion,
                firstArtifact.SchemaKey,
                firstArtifact.Kind,
                firstArtifact.CanonicalPayloadJson,
                [secondArtifactId],
                firstArtifact.SupersedesArtifactId);
            AnalysisArtifact cyclic = AnalysisArtifact.Create(
                firstArtifact.ArtifactId,
                firstArtifact.JobId,
                firstArtifact.Intent,
                draft,
                firstArtifact.GeneratedAtUtc);
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            context.Set<AnalysisArtifactPersistenceRow>().Update(
                AnalysisArtifactPersistenceRowCodec.Encode(
                    cyclic,
                    Target));
            await context.SaveChangesAsync();
        }

        internal async Task CorruptAcknowledgementAsync(
            Guid operationId,
            string corruption,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync(
                    cancellationToken);
            AnalysisJobAcknowledgementPersistenceRow row =
                await context.AnalysisJobAcknowledgements
                    .SingleAsync(
                        value => value.OperationId == operationId,
                        cancellationToken);
            if (corruption == "invalid-json")
            {
                row.PublicationJson = "{}";
                row.PublicationUtf8Bytes = 2;
                row.PublicationSha256 =
                    AnalysisCanonicalJson.ComputeSha256("{}");
            }
            else if (corruption == "wrong-publication-hash")
            {
                row.PublicationSha256 = new string('0', 64);
            }
            else if (corruption == "wrong-ack-record-hash")
            {
                row.RecordSha256 = new string('0', 64);
            }
            else
            {
                throw new ArgumentOutOfRangeException(nameof(corruption));
            }
            await context.SaveChangesAsync(cancellationToken);
        }

        internal async Task ReplaceAcknowledgementWithWrongJobAsync(
            AnalysisArtifactPublicationRequest request,
            JobSeed wrongJob,
            AnalysisArtifactPublicationRecord publication)
        {
            AnalysisJob completed = AnalysisJob.Restore(
                wrongJob.Job.JobId,
                wrongJob.Job.Intent,
                AnalysisJobState.Completed,
                revision: 3,
                attempt: wrongJob.Job.Attempt,
                claim: null,
                artifactId: publication.Artifact.ArtifactId,
                reasonCode: null,
                wrongJob.Job.CreatedAtUtc,
                CompletedAtUtc);
            var snapshot = new AnalysisJobSnapshot(
                wrongJob.Snapshot.Request,
                completed,
                wrongJob.Snapshot.Authorization,
                wrongJob.Snapshot.AuthorizedEffectFingerprint);
            AnalysisJobAcknowledgementPersistenceRow replacement =
                AnalysisJobOperationPersistenceRowCodec
                    .EncodeAcknowledgement(
                        request.OperationId,
                        AnalysisJobOperationFamily.Publication,
                        request.PayloadFingerprint,
                        wrongJob.Job.JobId,
                        nameof(
                            AnalysisArtifactPublishStatus
                                .ExistingSameTuple),
                        reasonCode: null,
                        snapshot,
                        publication,
                        CompletedAtUtc);
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            AnalysisJobAcknowledgementPersistenceRow existing =
                await context.AnalysisJobAcknowledgements
                    .SingleAsync(value =>
                        value.OperationId == request.OperationId);
            context.Entry(existing).CurrentValues.SetValues(replacement);
            await context.SaveChangesAsync();
        }

        internal async Task CorruptStoredPublicationRowsAsync(
            Guid artifactId,
            string corruption)
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            if (corruption == "artifact-record-hash")
            {
                AnalysisArtifactPersistenceRow row =
                    await context.Set<AnalysisArtifactPersistenceRow>()
                        .SingleAsync(value =>
                            value.ArtifactId == artifactId);
                row.RecordSha256 = new string('0', 64);
            }
            else if (corruption == "publication-record-hash")
            {
                AnalysisArtifactPublicationPersistenceRow row =
                    await context.Set<
                        AnalysisArtifactPublicationPersistenceRow>()
                        .SingleAsync(value =>
                            value.ArtifactId == artifactId);
                row.RecordSha256 = new string('0', 64);
            }
            else if (corruption == "creator-selection-mismatch")
            {
                AnalysisArtifactPersistenceRow artifact =
                    await context.Set<AnalysisArtifactPersistenceRow>()
                        .AsNoTracking()
                        .SingleAsync(value =>
                            value.ArtifactId == artifactId);
                AnalysisArtifactSelectionPersistenceRow selection =
                    await context.Set<
                        AnalysisArtifactSelectionPersistenceRow>()
                        .SingleAsync(value =>
                            value.JobId == artifact.CreatorJobId);
                context.Set<AnalysisArtifactSelectionPersistenceRow>()
                    .Remove(selection);
            }
            else
            {
                throw new ArgumentOutOfRangeException(nameof(corruption));
            }
            await context.SaveChangesAsync();
        }

        internal async Task CreateSelectionFailureTriggerAsync()
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            await context.Database.ExecuteSqlRawAsync(
                """
                CREATE TRIGGER test_fail_artifact_selection
                BEFORE INSERT ON analysis_artifact_selections
                BEGIN
                    SELECT RAISE(ABORT, 'test artifact selection failure');
                END;
                """);
        }

        internal async Task<RowCounts> ReadCountsAsync()
        {
            return new RowCounts(
                await CountTableAsync("analysis_artifacts"),
                await CountTableAsync("analysis_artifact_publications"),
                await CountTableAsync("analysis_artifact_selections"),
                await CountTableAsync("analysis_job_transitions"),
                await CountTableAsync("analysis_job_acknowledgements"));
        }

        internal async Task<bool> TableExistsAsync(string table)
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            DbConnection connection = context.Database.GetDbConnection();
            await connection.OpenAsync();
            await using DbCommand command = connection.CreateCommand();
            command.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name";
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = "$name";
            parameter.Value = table;
            command.Parameters.Add(parameter);
            return Convert.ToInt64(await command.ExecuteScalarAsync()) > 0;
        }

        internal async Task<long> CountTableAsync(string table)
        {
            if (!await TableExistsAsync(table))
            {
                return 0;
            }
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            DbConnection connection = context.Database.GetDbConnection();
            await connection.OpenAsync();
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
            return Convert.ToInt64(await command.ExecuteScalarAsync());
        }

        internal async Task AssertNoPublicationMutationAsync(
            long expectedArtifacts = 0)
        {
            RowCounts counts = await ReadCountsAsync();
            Assert.Equal(expectedArtifacts, counts.Artifacts);
            Assert.Equal(0, counts.Publications);
            Assert.Equal(0, counts.Selections);
            Assert.Equal(0, counts.Transitions);
            Assert.Equal(0, counts.Acknowledgements);
        }

        internal async Task<AnalysisArtifactPersistenceRow>
            ReadArtifactRowAsync(Guid artifactId)
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            return await context.Set<AnalysisArtifactPersistenceRow>()
                .AsNoTracking()
                .SingleAsync(row => row.ArtifactId == artifactId);
        }

        internal async Task<AnalysisArtifactPublicationPersistenceRow[]>
            ReadAndValidateDuplicatePublicationRowsAsync(
                AnalysisArtifactPublicationKey key,
                CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync(
                    cancellationToken);
            string parentArtifactIds =
                AnalysisPersistenceRowCodec.EncodeGuids(
                    key.ParentArtifactIds);
            AnalysisArtifactPublicationPersistenceRow[] rows =
                await context
                    .Set<AnalysisArtifactPublicationPersistenceRow>()
                    .AsNoTracking()
                    .Where(row =>
                        row.IntentFingerprint == key.IntentFingerprint
                        && row.ArtifactSchemaVersion == key.SchemaVersion
                        && row.ArtifactSchemaKey == key.SchemaKey
                        && row.ArtifactKind == key.Kind
                        && row.PayloadSha256 == key.PayloadSha256
                        && row.ParentArtifactIds == parentArtifactIds
                        && row.SupersedesArtifactId
                            == key.SupersedesArtifactId)
                    .OrderBy(row => row.ArtifactId)
                    .Take(2)
                    .ToArrayAsync(cancellationToken);
            foreach (AnalysisArtifactPublicationPersistenceRow row in rows)
            {
                AnalysisArtifactPersistenceRow artifactRow =
                    await context.Set<AnalysisArtifactPersistenceRow>()
                        .AsNoTracking()
                        .SingleAsync(
                            value => value.ArtifactId == row.ArtifactId,
                            cancellationToken);
                AnalysisArtifact artifact =
                    AnalysisArtifactPersistenceRowCodec.Decode(
                        artifactRow);
                _ = AnalysisArtifactPersistenceRowCodec.DecodePublication(
                    row,
                    artifact);
            }
            return rows;
        }

        internal async Task<string> ReadArtifactStorageFingerprintAsync(
            Guid artifactId)
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            AnalysisArtifactPersistenceRow artifact =
                await context.Set<AnalysisArtifactPersistenceRow>()
                    .AsNoTracking()
                    .SingleAsync(row => row.ArtifactId == artifactId);
            AnalysisArtifactPublicationPersistenceRow publication =
                await context.Set<
                    AnalysisArtifactPublicationPersistenceRow>()
                    .AsNoTracking()
                    .SingleAsync(row => row.ArtifactId == artifactId);
            return string.Join(
                '\n',
                artifact.PayloadSha256,
                artifact.ParentArtifactIds,
                artifact.RecordSha256,
                publication.PayloadSha256,
                publication.ParentArtifactIds,
                publication.PublicationKeyFingerprint,
                publication.RecordSha256);
        }

        internal async Task<AnalysisArtifactSelectionPersistenceRow>
            ReadSelectionRowAsync(Guid jobId)
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            return await context.Set<AnalysisArtifactSelectionPersistenceRow>()
                .AsNoTracking()
                .SingleAsync(row => row.JobId == jobId);
        }

        internal async Task<AnalysisJobPersistenceRow> ReadJobRowAsync(
            Guid jobId)
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            return await context.AnalysisJobs
                .AsNoTracking()
                .SingleAsync(row => row.JobId == jobId);
        }

        internal async Task<AnalysisJobAcknowledgementPersistenceRow>
            ReadAcknowledgementAsync(Guid operationId)
        {
            await using MediaDesktopDbContext context =
                await CreateContextFactory().CreateDbContextAsync();
            return await context.AnalysisJobAcknowledgements
                .AsNoTracking()
                .SingleAsync(row => row.OperationId == operationId);
        }

        internal IDbContextFactory<MediaDesktopDbContext>
            CreateContextFactory() =>
                new PublicationContextFactory(_options);

        public void Dispose() => _directory.Dispose();

        private static async Task SeedAssetAsync(
            MediaDesktopDbContext context,
            Guid assetId,
            string sourceSha,
            CancellationToken cancellationToken)
        {
            string filename = $"{assetId:N}.png";
            string relativePath = $"{assetId:N}/{filename}";
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO media_assets
                    (id, media_kind, actual_filename, relative_path,
                     normalized_relative_path, display_name, size, sha256,
                     series_id, metadata_version, created_at_utc, updated_at_utc)
                VALUES
                    ({assetId}, {"image"}, {filename}, {relativePath},
                     {relativePath.ToUpperInvariant()}, {"Publication fixture"},
                     {1}, {sourceSha}, {(Guid?)null}, {3},
                     {ScopeStartsAtUtc}, {ScopeStartsAtUtc})
                """,
                cancellationToken);
        }

        private static DbContextOptions<MediaDesktopDbContext>
            CreateOptions(FixtureModel model, string databasePath)
        {
            var builder =
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(
                        $"Data Source={databasePath};Pooling=False");
            if (model == FixtureModel.ArtifactOnly)
            {
                builder.ReplaceService<
                    IModelCustomizer,
                    ArtifactOnlyModelCustomizer>();
            }
            else if (model == FixtureModel.Full)
            {
                builder.ReplaceService<
                    IModelCustomizer,
                    FullModelCustomizer>();
            }
            else if (model
                == FixtureModel.FullWithDuplicatePublicationTupleRows)
            {
                builder.ReplaceService<
                    IModelCustomizer,
                    FullWithDuplicatePublicationTupleRowsModelCustomizer>();
            }
            else if (model == FixtureModel.NoJob)
            {
                builder.ReplaceService<
                    IModelCustomizer,
                    NoJobModelCustomizer>();
            }
            else if (model == FixtureModel.NoAcknowledgement)
            {
                builder.ReplaceService<
                    IModelCustomizer,
                    NoAcknowledgementModelCustomizer>();
            }
            return builder.Options;
        }
    }

    private sealed class ManualFixture
    {
        private ManualFixture(
            AnalysisManualScope scope,
            AnalysisManualHead? head,
            AnalysisManualRevision? revision)
        {
            Scope = scope;
            Head = head;
            Revision = revision;
            Fingerprint = AnalysisManualStateFingerprint.Compute(
                scope,
                head);
        }

        internal AnalysisManualScope Scope { get; }

        internal AnalysisManualHead? Head { get; }

        internal AnalysisManualRevision? Revision { get; }

        internal string Fingerprint { get; }

        internal static ManualFixture Empty(
            AnalysisManualScope scope) =>
            new(scope, head: null, revision: null);

        internal static ManualFixture Create(
            AnalysisManualScope scope,
            AnalysisTargetIdentity target)
        {
            Guid revisionId = Guid.NewGuid();
            AnalysisManualRevision revision =
                AnalysisManualRevision.Create(
                    revisionId,
                    scope,
                    target,
                    AnalysisManualRevisionKind.Correction,
                    revision: 1,
                    AnalysisMetadataManualValue.Serialize("fixture"),
                    supersedesRevisionId: null,
                    excludesMachineResult: false,
                    ManualRevisionAtUtc);
            var head = new AnalysisManualHead(
                scope,
                revision: 1,
                revisionId);
            return new ManualFixture(scope, head, revision);
        }
    }

    private sealed record JobSeed(
        string Name,
        AnalysisJobSnapshot Snapshot,
        AnalysisJobClaim Claim)
    {
        internal AnalysisJob Job => Snapshot.Job;
    }

    private sealed record RowCounts(
        long Artifacts,
        long Publications,
        long Selections,
        long Transitions,
        long Acknowledgements);

    private sealed class PublicationContextFactory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(options);

        public Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new MediaDesktopDbContext(options));
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow)
        : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class MutableTimeProvider(DateTimeOffset utcNow)
        : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        internal void Set(DateTimeOffset value) =>
            _utcNow = value;

        public override DateTimeOffset GetUtcNow() =>
            _utcNow;
    }

    private sealed class TransactionFaultInterceptor
        : DbTransactionInterceptor
    {
        internal TransactionFaultMode Mode { get; set; }

        public override async ValueTask<InterceptionResult>
            TransactionCommittingAsync(
                DbTransaction transaction,
                TransactionEventData eventData,
                InterceptionResult result,
                CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Mode == TransactionFaultMode.BeforeCommit)
            {
                throw new IOException(
                    "test.transaction_committing_failure");
            }
            return await base.TransactionCommittingAsync(
                transaction,
                eventData,
                result,
                cancellationToken);
        }

        public override async Task TransactionCommittedAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Mode == TransactionFaultMode.AfterCommit)
            {
                throw new IOException(
                    "test.transaction_committed_failure");
            }
            await base.TransactionCommittedAsync(
                transaction,
                eventData,
                cancellationToken);
        }
    }

    private sealed class PublishedReadQueryFaultInterceptor
        : DbCommandInterceptor
    {
        internal bool Enabled { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>>
            ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Enabled
                && command.CommandText.Contains(
                    "analysis_artifact_publications",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException(
                    "test.published_read_query_failure");
            }
            return await base.ReaderExecutingAsync(
                command,
                eventData,
                result,
                cancellationToken);
        }
    }

    private sealed class ScriptedTimeProvider(
        params DateTimeOffset[] values)
        : TimeProvider
    {
        private readonly Queue<DateTimeOffset> _values = new(values);

        public override DateTimeOffset GetUtcNow()
        {
            DateTimeOffset current = _values.Peek();
            if (_values.Count > 1)
            {
                _values.Dequeue();
            }
            return current;
        }
    }

    private sealed class ThrowingTimeProvider(
        int throwOnCall,
        params DateTimeOffset[] values)
        : TimeProvider
    {
        private readonly Queue<DateTimeOffset> _values = new(values);
        private int _calls;

        public override DateTimeOffset GetUtcNow()
        {
            int call = Interlocked.Increment(ref _calls);
            if (call == throwOnCall)
            {
                throw new InvalidOperationException(
                    "test.published_read_clock_failure");
            }
            DateTimeOffset current = _values.Peek();
            if (_values.Count > 1)
            {
                _values.Dequeue();
            }
            return current;
        }
    }

    private sealed class CapturingDiagnosticSink
        : IAnalysisJobStoreDiagnosticSink
    {
        private readonly List<AnalysisJobStoreDiagnostic> _reports = [];

        internal IReadOnlyList<AnalysisJobStoreDiagnostic> Reports =>
            _reports;

        public ValueTask ReceiveAsync(
            AnalysisJobStoreDiagnostic diagnostic,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _reports.Add(diagnostic);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TestSpaceGate(
        SpaceContext context,
        IDbContextFactory<MediaDesktopDbContext> contexts,
        Action? afterContextDispose)
        : IAnalysisGrantPersistenceSpaceGate
    {
        public ValueTask<
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>> AcquireAsync(
            SpaceId expectedSpaceId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IAnalysisGrantPersistenceSpaceUse use =
                new TestSpaceUse(
                    context,
                    contexts,
                    afterContextDispose);
            return ValueTask.FromResult(
                expectedSpaceId == context.SpaceId
                    ? AnalysisGrantPersistenceGateResult<
                        IAnalysisGrantPersistenceSpaceUse>.Verified(use)
                    : throw new InvalidOperationException(
                        "test.space_mismatch"));
        }
    }

    private sealed class TestSpaceUse(
        SpaceContext context,
        IDbContextFactory<MediaDesktopDbContext> contexts,
        Action? afterContextDispose)
        : IAnalysisGrantPersistenceSpaceUse
    {
        private readonly TestRootClaimLease _lease = new(context);
        private int _opened;

        public SpaceContext Context { get; } = context;

        public RootIdentity DatabaseIdentity { get; } =
            context.DataRoot.Identity;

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
            MediaDesktopDbContext context =
                await contexts.CreateDbContextAsync(cancellationToken);
            return new TestContextUse(context, afterContextDispose);
        }

        public ValueTask DisposeAsync() =>
            _lease.DisposeAsync();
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

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
