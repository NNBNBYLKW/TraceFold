using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;
using Xunit;

namespace TraceFold.Media.Application.Tests.Analysis;

/// <summary>
/// Pure persistence-contract values. These tests do not open a DbContext,
/// execute SQL, access content or acquire a live grant.
/// </summary>
public sealed class AnalysisPersistenceContractTests
{
    private static readonly Guid SpaceId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid AssetId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid PageId =
        Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid TrackId =
        Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid JobId =
        Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid GrantId =
        Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly DateTimeOffset ObservedAt =
        new(2026, 10, 31, 9, 0, 0, TimeSpan.Zero);
    private const string SourceSha =
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string ChangedSourceSha =
        "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private const string ParametersSha =
        "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";

    [Fact]
    public void Intent_fingerprint_has_a_versioned_uppercase_sha256_shape()
    {
        AnalysisIntentIdentity intent = ContentOnlyOcrIntent();

        string fingerprint =
            AnalysisIntentCanonicalIdentity.ComputeFingerprint(intent);

        Assert.Equal(
            "tracefold.analysis.intent.v1",
            AnalysisIntentCanonicalIdentity.SchemaIdentity);
        Assert.Matches("^[0-9A-F]{64}$", fingerprint);
        Assert.NotEqual(intent.ParameterFingerprint, fingerprint);
    }

    [Fact]
    public void Same_semantic_intent_is_stable_even_when_lifecycle_changes()
    {
        AnalysisProcessorIdentity processor = Processor(
            AnalysisCapability.Ocr,
            AnalysisInputDependency.ContentSha256);
        AnalysisIntentIdentity first = Intent(
            Target(lifecycleVersion: 1),
            processor,
            AnalysisWholeAssetLocator.Instance);
        AnalysisIntentIdentity second = Intent(
            Target(lifecycleVersion: 9),
            processor,
            AnalysisWholeAssetLocator.Instance);

        Assert.Equal(first, second);
        Assert.Equal(
            AnalysisIntentCanonicalIdentity.ComputeFingerprint(first),
            AnalysisIntentCanonicalIdentity.ComputeFingerprint(second));
    }

    [Fact]
    public void Scope_and_content_identity_are_full_intent_key_dimensions()
    {
        AnalysisIntentIdentity baseline = ContentOnlyOcrIntent();
        AnalysisIntentIdentity changedSpace = Intent(
            Target(spaceId: Guid.NewGuid()),
            baseline.Processor,
            baseline.Locator);
        AnalysisIntentIdentity changedAsset = Intent(
            Target(assetId: Guid.NewGuid()),
            baseline.Processor,
            baseline.Locator);
        AnalysisIntentIdentity changedContent = Intent(
            Target(sourceSha: ChangedSourceSha),
            baseline.Processor,
            baseline.Locator);

        Assert.NotEqual(
            Fingerprint(baseline),
            Fingerprint(changedSpace));
        Assert.NotEqual(
            Fingerprint(baseline),
            Fingerprint(changedAsset));
        Assert.NotEqual(
            Fingerprint(baseline),
            Fingerprint(changedContent));
    }

    [Fact]
    public void Undeclared_versions_do_not_change_the_intent_key()
    {
        AnalysisProcessorIdentity processor = Processor(
            AnalysisCapability.Ocr,
            AnalysisInputDependency.ContentSha256);
        AnalysisIntentIdentity baseline = Intent(
            Target(
                metadataVersion: 2,
                pageOrderVersion: null,
                lifecycleVersion: 1),
            processor);
        AnalysisIntentIdentity metadataAndPageChanged = Intent(
            Target(
                metadataVersion: 8,
                pageOrderVersion: 7,
                lifecycleVersion: 2),
            processor);

        Assert.Null(baseline.InputVersions.MetadataVersion);
        Assert.Null(baseline.InputVersions.PageOrderVersion);
        Assert.Equal(
            Fingerprint(baseline),
            Fingerprint(metadataAndPageChanged));
    }

    [Fact]
    public void Declared_metadata_and_page_versions_change_the_intent_key_independently()
    {
        AnalysisProcessorIdentity metadataRule = Processor(
            AnalysisCapability.MetadataRuleCandidates,
            AnalysisInputDependency.ContentSha256
                | AnalysisInputDependency.MetadataVersion);
        AnalysisIntentIdentity metadataBaseline = Intent(
            Target(metadataVersion: 2, pageOrderVersion: 3),
            metadataRule);
        AnalysisIntentIdentity metadataChanged = Intent(
            Target(metadataVersion: 4, pageOrderVersion: 3),
            metadataRule);
        AnalysisIntentIdentity metadataPageOnlyChanged = Intent(
            Target(metadataVersion: 2, pageOrderVersion: 5),
            metadataRule);
        AnalysisProcessorIdentity orderSensitive = Processor(
            AnalysisCapability.Ocr,
            AnalysisInputDependency.ContentSha256
                | AnalysisInputDependency.PageOrderVersion);
        AnalysisIntentIdentity pageBaseline = Intent(
            Target(metadataVersion: 2, pageOrderVersion: 3),
            orderSensitive);
        AnalysisIntentIdentity pageChanged = Intent(
            Target(metadataVersion: 2, pageOrderVersion: 5),
            orderSensitive);
        AnalysisIntentIdentity pageMetadataOnlyChanged = Intent(
            Target(metadataVersion: 4, pageOrderVersion: 3),
            orderSensitive);

        Assert.NotEqual(
            Fingerprint(metadataBaseline),
            Fingerprint(metadataChanged));
        Assert.Equal(
            Fingerprint(metadataBaseline),
            Fingerprint(metadataPageOnlyChanged));
        Assert.NotEqual(
            Fingerprint(pageBaseline),
            Fingerprint(pageChanged));
        Assert.Equal(
            Fingerprint(pageBaseline),
            Fingerprint(pageMetadataOnlyChanged));
    }

    [Theory]
    [InlineData("processor-key")]
    [InlineData("processor-version")]
    [InlineData("capability")]
    [InlineData("dependencies")]
    [InlineData("model")]
    public void Processor_and_model_identity_change_the_full_key(
        string dimension)
    {
        AnalysisIntentIdentity baseline = ContentOnlyOcrIntent();
        AnalysisProcessorIdentity changed = dimension switch
        {
            "processor-key" => Processor(
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256,
                processorKey: "other"),
            "processor-version" => Processor(
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256,
                processorVersion: "2"),
            "capability" => Processor(
                AnalysisCapability.Transcription,
                AnalysisInputDependency.ContentSha256),
            "dependencies" => Processor(
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256
                    | AnalysisInputDependency.PageOrderVersion),
            "model" => Processor(
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256,
                modelKey: "local-ocr",
                modelVersion: "2026.1"),
            _ => throw new InvalidOperationException()
        };
        AnalysisIntentIdentity changedIntent = Intent(
            Target(),
            changed,
            baseline.Locator);

        Assert.NotEqual(
            Fingerprint(baseline),
            Fingerprint(changedIntent));
    }

    [Fact]
    public void Typed_locator_and_parameter_identity_change_the_full_key()
    {
        AnalysisProcessorIdentity processor = Processor(
            AnalysisCapability.Ocr,
            AnalysisInputDependency.ContentSha256);
        AnalysisIntentIdentity whole = Intent(
            Target(),
            processor,
            AnalysisWholeAssetLocator.Instance);
        AnalysisIntentIdentity page = Intent(
            Target(),
            processor,
            new AnalysisPageRegionLocator(
                PageId, 1, 2, 3, 4));
        AnalysisIntentIdentity face = Intent(
            Target(),
            processor,
            new AnalysisFaceRegionLocator(
                PageId, 0, 1, 2, 3, 4));
        AnalysisIntentIdentity audio = Intent(
            Target(),
            processor,
            new AnalysisAudioRangeLocator(
                TrackId, 10, 20));
        AnalysisIntentIdentity parameters = Intent(
            Target(),
            processor,
            AnalysisWholeAssetLocator.Instance,
            new string('D', 64));

        string wholeFingerprint = Fingerprint(whole);
        Assert.NotEqual(wholeFingerprint, Fingerprint(page));
        Assert.NotEqual(wholeFingerprint, Fingerprint(face));
        Assert.NotEqual(wholeFingerprint, Fingerprint(audio));
        Assert.NotEqual(wholeFingerprint, Fingerprint(parameters));
        Assert.Equal(
            wholeFingerprint,
            AnalysisIntentCanonicalIdentity.ComputeFingerprint(
                Intent(
                    Target(),
                    processor,
                    AnalysisWholeAssetLocator.Instance)));
    }

    [Fact]
    public void Declared_page_order_requires_an_observed_target_version()
    {
        AnalysisProcessorIdentity processor = Processor(
            AnalysisCapability.Ocr,
            AnalysisInputDependency.ContentSha256
                | AnalysisInputDependency.PageOrderVersion);

        AnalysisContractException error =
            Assert.Throws<AnalysisContractException>(() =>
                _ = Intent(
                    Target(pageOrderVersion: null),
                    processor));

        Assert.Equal(
            AnalysisContractCode.InvalidIdentity,
            error.Code);
    }

    [Fact]
    public void Null_intent_cannot_be_fingerprinted()
    {
        Assert.Throws<ArgumentNullException>(() =>
            _ = AnalysisIntentCanonicalIdentity.ComputeFingerprint(
                null!));
    }

    [Fact]
    public void Same_semantic_request_payload_has_a_stable_float_free_fingerprint()
    {
        AnalysisIntentIdentity intent = ContentOnlyOcrIntent();
        AnalysisJobRequest first = Request(
            intent,
            requestId: Guid.NewGuid());
        AnalysisJobRequest replay = Request(
            intent,
            requestId: Guid.NewGuid());

        Assert.NotEqual(first.RequestId, replay.RequestId);
        Assert.Equal(first.IntentFingerprint, replay.IntentFingerprint);
        Assert.Equal(first.PayloadFingerprint, replay.PayloadFingerprint);
        Assert.Matches("^[0-9A-F]{64}$", first.IntentFingerprint);
        Assert.Matches("^[0-9A-F]{64}$", first.PayloadFingerprint);
    }

    [Fact]
    public void Request_mode_and_retry_identity_change_payload_fingerprint()
    {
        AnalysisIntentIdentity intent = ContentOnlyOcrIntent();
        AnalysisJobRequest baseline = Request(intent);
        AnalysisJobRequest coalescing = Request(
            intent,
            mode: AnalysisRequestMode.CoalesceActive);
        AnalysisJobRequest retry = Request(
            intent,
            retryOfJobId:
                Guid.Parse("77777777-7777-7777-7777-777777777777"));
        AnalysisJobRequest changedIntent = Request(
            Intent(
                Target(),
                intent.Processor,
                intent.Locator,
                new string('D', 64)));

        Assert.Equal(
            baseline.IntentFingerprint,
            coalescing.IntentFingerprint);
        Assert.NotEqual(
            baseline.PayloadFingerprint,
            coalescing.PayloadFingerprint);
        Assert.NotEqual(
            baseline.PayloadFingerprint,
            retry.PayloadFingerprint);
        Assert.NotEqual(
            baseline.PayloadFingerprint,
            changedIntent.PayloadFingerprint);
    }

    [Fact]
    public void Coalescing_request_cannot_also_retry_a_job()
    {
        AssertInvalidJob(() =>
            _ = Request(
                ContentOnlyOcrIntent(),
                mode: AnalysisRequestMode.CoalesceActive,
                retryOfJobId: Guid.NewGuid()));
    }

    [Fact]
    public void Restore_rejects_a_fingerprint_that_does_not_match_the_payload()
    {
        AnalysisJobRequest request = Request(
            ContentOnlyOcrIntent());
        AnalysisJobRequest restored = AnalysisJobRequest.Restore(
            request.RequestId,
            request.Intent,
            request.IntentFingerprint,
            request.PayloadFingerprint,
            request.Mode,
            request.RetryOfJobId,
            request.RequestedAtUtc);

        Assert.Equal(request, restored);

        AssertInvalidJob(() =>
            _ = AnalysisJobRequest.Restore(
                request.RequestId,
                request.Intent,
                ChangedFingerprint(request.IntentFingerprint),
                request.PayloadFingerprint,
                request.Mode,
                request.RetryOfJobId,
                request.RequestedAtUtc));
        AssertInvalidJob(() =>
            _ = AnalysisJobRequest.Restore(
                request.RequestId,
                request.Intent,
                request.IntentFingerprint,
                ChangedFingerprint(request.PayloadFingerprint),
                request.Mode,
                request.RetryOfJobId,
                request.RequestedAtUtc));
    }

    [Fact]
    public void Snapshot_rejects_changed_intent_created_before_request_self_retry_and_space_mismatch()
    {
        AnalysisIntentIdentity intent = ContentOnlyOcrIntent();
        AnalysisJobRequest request = Request(intent);
        AnalysisJob job = QueuedJob(intent);
        AnalysisAuthorizationBinding authorization =
            AuthorizationBinding();
        string effectFingerprint =
            AuthorizedRequest(
                request,
                Target(),
                AnalysisCapability.Ocr,
                SourceGeneration()).EffectFingerprint;

        AssertInvalidJob(() =>
            _ = new AnalysisJobSnapshot(
                request,
                QueuedJob(
                    Intent(
                        Target(assetId: Guid.NewGuid()),
                        intent.Processor,
                        intent.Locator)),
                authorization,
                effectFingerprint));
        AssertInvalidJob(() =>
            _ = new AnalysisJobSnapshot(
                Request(
                    intent,
                    requestedAt:
                        ObservedAt),
                QueuedJob(
                    intent,
                    ObservedAt.AddTicks(-1)),
                authorization,
                effectFingerprint));
        AssertInvalidJob(() =>
            _ = new AnalysisJobSnapshot(
                Request(
                    intent,
                    retryOfJobId: job.JobId),
                job,
                authorization,
                effectFingerprint));
        AssertInvalidJob(() =>
            _ = new AnalysisJobSnapshot(
                request,
                job,
                new AnalysisAuthorizationBinding(
                    GrantId,
                    Target(),
                    new AnalysisGrantSourceGeneration(
                        Guid.NewGuid(),
                        1,
                        1,
                        0)),
                effectFingerprint));
    }

    [Fact]
    public void Snapshot_accepts_the_same_request_job_intent_and_source_space()
    {
        AnalysisIntentIdentity intent = ContentOnlyOcrIntent();
        AnalysisJobRequest request = Request(intent);
        AnalysisJob job = QueuedJob(intent);
        AnalysisJobSnapshot snapshot = new(
            request,
            job,
            AuthorizationBinding(),
            AuthorizedRequest(
                request,
                Target(),
                AnalysisCapability.Ocr,
                SourceGeneration()).EffectFingerprint);

        Assert.Same(request, snapshot.Request);
        Assert.Same(job, snapshot.Job);
        Assert.Equal(
            SpaceId,
            snapshot.Authorization.Generation.SpaceId);
        Assert.Matches(
            "^[0-9A-F]{64}$",
            snapshot.AuthorizedEffectFingerprint);
        AssertInvalidJob(() =>
            _ = new AnalysisJobSnapshot(
                request,
                job,
                AuthorizationBinding(),
                new string('D', 64)));
    }

    [Fact]
    public void Authorized_request_requires_exact_target_locator_and_capability()
    {
        AnalysisTargetIdentity target = Target();
        AnalysisProcessorIdentity processor = Processor(
            AnalysisCapability.Ocr,
            AnalysisInputDependency.ContentSha256);
        AnalysisIntentIdentity intent = Intent(
            target,
            processor);
        AnalysisJobRequest request = Request(intent);
        AnalysisGrantValidationRequest authorization =
            GrantValidationRequest(
                target,
                intent.Locator,
                AnalysisCapability.Ocr);
        AnalysisGrantSourceGeneration generation =
            SourceGeneration();

        var valid = new AnalysisAuthorizedJobRequest(
            request,
            authorization,
            generation);
        Assert.Same(request, valid.Request);
        AssertInvalidJob(() =>
            _ = new AnalysisAuthorizedJobRequest(
                request,
                GrantValidationRequest(
                    Target(assetId: Guid.NewGuid()),
                    intent.Locator,
                    AnalysisCapability.Ocr),
                generation));
        AssertInvalidJob(() =>
            _ = new AnalysisAuthorizedJobRequest(
                request,
                GrantValidationRequest(
                    target,
                    new AnalysisPageRegionLocator(
                        PageId, 0, 0, 1, 1),
                    AnalysisCapability.Ocr),
                generation));
        AssertInvalidJob(() =>
            _ = new AnalysisAuthorizedJobRequest(
                request,
                GrantValidationRequest(
                    target,
                    intent.Locator,
                    AnalysisCapability.Transcription),
                generation));
        AssertInvalidJob(() =>
            _ = new AnalysisAuthorizedJobRequest(
                request,
                GrantValidationRequest(
                    Target(sourceSha: ChangedSourceSha),
                    intent.Locator,
                    AnalysisCapability.Ocr),
                generation));
        AssertInvalidJob(() =>
            _ = new AnalysisAuthorizedJobRequest(
                request,
                GrantValidationRequest(
                    Target(spaceId: Guid.NewGuid()),
                    intent.Locator,
                    AnalysisCapability.Ocr),
                generation));
    }

    [Fact]
    public void Authorized_effect_excludes_read_time_but_binds_full_current_authorization()
    {
        AnalysisTargetIdentity target = Target(
            lifecycleVersion: 4);
        AnalysisProcessorIdentity processor = Processor(
            AnalysisCapability.Ocr,
            AnalysisInputDependency.ContentSha256);
        AnalysisJobRequest request = Request(
            Intent(target, processor));
        AnalysisGrantSourceGeneration generation =
            SourceGeneration();
        AnalysisGrantValidationRequest firstAuthorization =
            new(
                GrantId,
                target,
                request.Intent.Locator,
                AnalysisCapability.Ocr,
                ObservedAt);
        AnalysisGrantValidationRequest laterObservation =
            firstAuthorization with
            {
                EvaluatedAtUtc = ObservedAt.AddMinutes(1)
            };
        AnalysisGrantValidationRequest changedGrant =
            firstAuthorization with
            {
                GrantId = Guid.NewGuid()
            };
        AnalysisGrantValidationRequest changedLifecycle =
            firstAuthorization with
            {
                Target = Target(lifecycleVersion: 5)
            };
        AnalysisGrantValidationRequest changedMetadata =
            firstAuthorization with
            {
                Target = Target(
                    metadataVersion: 9,
                    lifecycleVersion: 4)
            };
        AnalysisGrantValidationRequest changedPageOrder =
            firstAuthorization with
            {
                Target = Target(
                    pageOrderVersion: 7,
                    lifecycleVersion: 4)
            };

        var first = new AnalysisAuthorizedJobRequest(
            request,
            firstAuthorization,
            generation);
        var later = new AnalysisAuthorizedJobRequest(
            request,
            laterObservation,
            generation);
        var grantChanged = new AnalysisAuthorizedJobRequest(
            request,
            changedGrant,
            generation);
        var generationChanged = new AnalysisAuthorizedJobRequest(
            request,
            firstAuthorization,
            new AnalysisGrantSourceGeneration(
                SpaceId,
                sourceRevision: 2,
                restoreGeneration: 2,
                revocationGeneration: 1));
        var lifecycleChanged = new AnalysisAuthorizedJobRequest(
            request,
            changedLifecycle,
            generation);
        var metadataChanged = new AnalysisAuthorizedJobRequest(
            request,
            changedMetadata,
            generation);
        var pageOrderChanged = new AnalysisAuthorizedJobRequest(
            request,
            changedPageOrder,
            generation);

        Assert.Equal(first.EffectFingerprint, later.EffectFingerprint);
        Assert.Equal(
            request.PayloadFingerprint,
            grantChanged.Request.PayloadFingerprint);
        Assert.NotEqual(
            first.EffectFingerprint,
            grantChanged.EffectFingerprint);
        Assert.NotEqual(
            first.EffectFingerprint,
            generationChanged.EffectFingerprint);
        Assert.NotEqual(
            first.EffectFingerprint,
            lifecycleChanged.EffectFingerprint);
        Assert.NotEqual(
            first.EffectFingerprint,
            metadataChanged.EffectFingerprint);
        Assert.NotEqual(
            first.EffectFingerprint,
            pageOrderChanged.EffectFingerprint);
        Assert.Equal(
            "analysis.persistence.binding_conflict",
            AnalysisPersistenceCode.BindingConflict);
        Assert.True(Enum.IsDefined(
            AnalysisJobRequestStatus.BindingConflict));
    }

    [Fact]
    public void Grant_source_generation_and_authorization_binding_fail_closed_on_invalid_scope()
    {
        AnalysisGrantSourceGeneration generation =
            SourceGeneration();
        Assert.Equal(SpaceId, generation.SpaceId);
        Assert.Equal(1, generation.SourceRevision);
        Assert.Equal(1, generation.RestoreGeneration);
        Assert.Equal(0, generation.RevocationGeneration);

        AssertInvalidGrant(() =>
            _ = new AnalysisGrantSourceGeneration(
                Guid.Empty, 0, 1, 0));
        AssertInvalidGrant(() =>
            _ = new AnalysisGrantSourceGeneration(
                SpaceId, -1, 1, 0));
        AssertInvalidGrant(() =>
            _ = new AnalysisGrantSourceGeneration(
                SpaceId, 0, 0, 0));
        AssertInvalidGrant(() =>
            _ = new AnalysisGrantSourceGeneration(
                SpaceId, 0, 1, -1));
        AssertInvalidJob(() =>
            _ = new AnalysisAuthorizationBinding(
                Guid.Empty,
                Target(),
                generation));
        AssertInvalidJob(() =>
            _ = new AnalysisAuthorizationBinding(
                GrantId,
                Target(),
                null!));
        AssertInvalidJob(() =>
            _ = new AnalysisAuthorizationBinding(
                GrantId,
                Target(spaceId: Guid.NewGuid()),
                generation));
    }

    [Fact]
    public void Job_restore_requires_state_revision_reason_claim_and_artifact_shape()
    {
        AnalysisIntentIdentity intent = ContentOnlyOcrIntent();
        Guid artifactId = Guid.NewGuid();
        var claim = new AnalysisJobClaim(
            Guid.NewGuid(),
            Guid.NewGuid(),
            ObservedAt,
            ObservedAt.AddMinutes(5));

        AnalysisJob queued = AnalysisJob.Restore(
            JobId,
            intent,
            AnalysisJobState.Queued,
            revision: 0,
            attempt: 1,
            claim: null,
            artifactId: null,
            reasonCode: null,
            ObservedAt,
            ObservedAt);
        AnalysisJob running = AnalysisJob.Restore(
            JobId,
            intent,
            AnalysisJobState.Running,
            revision: 2,
            attempt: 1,
            claim,
            artifactId: null,
            reasonCode: null,
            ObservedAt,
            ObservedAt.AddSeconds(1));
        AnalysisJob completed = AnalysisJob.Restore(
            JobId,
            intent,
            AnalysisJobState.Completed,
            revision: 3,
            attempt: 1,
            claim: null,
            artifactId,
            reasonCode: null,
            ObservedAt,
            ObservedAt.AddSeconds(2));
        AnalysisJob resumedQueued = AnalysisJob.Restore(
            JobId,
            intent,
            AnalysisJobState.Queued,
            revision: 4,
            attempt: 2,
            claim: null,
            artifactId: null,
            reasonCode: null,
            ObservedAt,
            ObservedAt.AddSeconds(4));

        Assert.Equal(AnalysisJobState.Queued, queued.State);
        Assert.Equal(AnalysisJobState.Running, running.State);
        Assert.Equal(AnalysisJobState.Completed, completed.State);
        Assert.Equal(AnalysisJobState.Queued, resumedQueued.State);
        Assert.Equal(2, resumedQueued.Attempt);

        AssertInvalidJob(() =>
            _ = AnalysisJob.Restore(
                JobId,
                intent,
                AnalysisJobState.Completed,
                revision: 0,
                attempt: 1,
                claim: null,
                artifactId,
                reasonCode: null,
                ObservedAt,
                ObservedAt));
        AssertInvalidJob(() =>
            _ = AnalysisJob.Restore(
                JobId,
                intent,
                AnalysisJobState.Completed,
                revision: 1,
                attempt: 1,
                claim: null,
                artifactId,
                reasonCode: null,
                ObservedAt,
                ObservedAt));
        AssertInvalidJob(() =>
            _ = AnalysisJob.Restore(
                JobId,
                intent,
                AnalysisJobState.Completed,
                revision: 3,
                attempt: 1,
                claim: null,
                artifactId: null,
                reasonCode: null,
                ObservedAt,
                ObservedAt));
        AssertInvalidJob(() =>
            _ = AnalysisJob.Restore(
                JobId,
                intent,
                AnalysisJobState.Queued,
                revision: 0,
                attempt: 2,
                claim: null,
                artifactId: null,
                reasonCode: null,
                ObservedAt,
                ObservedAt));
        AssertInvalidJob(() =>
            _ = AnalysisJob.Restore(
                JobId,
                intent,
                AnalysisJobState.Running,
                revision: 2,
                attempt: 1,
                claim: new AnalysisJobClaim(
                    claim.OwnerId,
                    claim.OwnershipToken,
                    ObservedAt.AddTicks(-1),
                    claim.ExpiresAtUtc),
                artifactId: null,
                reasonCode: null,
                ObservedAt,
                ObservedAt.AddSeconds(1)));
        foreach (AnalysisJobState state in new[]
        {
            AnalysisJobState.Interrupted,
            AnalysisJobState.Failed,
            AnalysisJobState.Stale
        })
        {
            AssertInvalidJob(() =>
                _ = AnalysisJob.Restore(
                    JobId,
                    intent,
                    state,
                    revision: 2,
                    attempt: 1,
                    claim: null,
                    artifactId: null,
                    reasonCode: null,
                    ObservedAt,
                    ObservedAt));
        }
        AssertInvalidJob(() =>
            _ = AnalysisJob.Restore(
                JobId,
                intent,
                AnalysisJobState.Running,
                revision: 1,
                attempt: 1,
                claim: null,
                artifactId: null,
                reasonCode: null,
                ObservedAt,
                ObservedAt));
        AssertInvalidJob(() =>
            _ = AnalysisJob.Restore(
                JobId,
                intent,
                AnalysisJobState.Queued,
                revision: 0,
                attempt: 1,
                claim,
                artifactId: null,
                reasonCode: null,
                ObservedAt,
                ObservedAt));
    }

    [Fact]
    public void Claim_and_renew_request_values_require_current_scoped_generation()
    {
        AnalysisTargetIdentity target = Target();
        AnalysisGrantValidationRequest authorization =
            GrantValidationRequest(
                target,
                AnalysisWholeAssetLocator.Instance,
                AnalysisCapability.Ocr);
        AnalysisGrantSourceGeneration generation =
            SourceGeneration();
        Guid ownerId = Guid.NewGuid();
        Guid ownershipToken = Guid.NewGuid();
        Guid claimTransitionId = Guid.NewGuid();
        Guid renewalTransitionId = Guid.NewGuid();

        var claim = new AnalysisClaimNextRequest(
            claimTransitionId,
            SpaceId,
            ownerId,
            ownershipToken,
            ObservedAt,
            ObservedAt.AddMinutes(1),
            authorization,
            generation);
        var renewal = new AnalysisLeaseRenewalRequest(
            renewalTransitionId,
            JobId,
            expectedRevision: 1,
            ownerId: ownerId,
            ownershipToken: ownershipToken,
            renewedAtUtc: ObservedAt,
            expiresAtUtc: ObservedAt.AddMinutes(1),
            authorization: authorization,
            expectedSourceGeneration: generation);
        AnalysisGrantValidationRequest laterAuthorization =
            authorization with
            {
                EvaluatedAtUtc = ObservedAt.AddMinutes(1)
            };
        var retriedClaim = new AnalysisClaimNextRequest(
            claimTransitionId,
            SpaceId,
            ownerId,
            ownershipToken,
            ObservedAt,
            ObservedAt.AddMinutes(1),
            laterAuthorization,
            generation);
        var retriedRenewal = new AnalysisLeaseRenewalRequest(
            renewalTransitionId,
            JobId,
            expectedRevision: 1,
            ownerId: ownerId,
            ownershipToken: ownershipToken,
            renewedAtUtc: ObservedAt,
            expiresAtUtc: ObservedAt.AddMinutes(1),
            authorization: laterAuthorization,
            expectedSourceGeneration: generation);

        Assert.Equal(SpaceId, claim.SpaceId);
        Assert.Equal(1, renewal.ExpectedRevision);
        Assert.NotEqual(
            authorization.EvaluatedAtUtc,
            retriedClaim.Authorization.EvaluatedAtUtc);
        Assert.NotEqual(
            authorization.EvaluatedAtUtc,
            retriedRenewal.Authorization.EvaluatedAtUtc);
        Assert.True(
            retriedClaim.ClaimedAtUtc
            < retriedClaim.Authorization.EvaluatedAtUtc);
        Assert.True(
            retriedRenewal.RenewedAtUtc
            < retriedRenewal.Authorization.EvaluatedAtUtc);
        Assert.Equal(
            claim.PayloadFingerprint,
            retriedClaim.PayloadFingerprint);
        Assert.Equal(
            renewal.PayloadFingerprint,
            retriedRenewal.PayloadFingerprint);
        Assert.Equal(
            AnalysisJobOperationFingerprint.ClaimNext(
                claimTransitionId,
                SpaceId,
                ownerId,
                ownershipToken,
                ObservedAt,
                ObservedAt.AddMinutes(1),
                authorization,
                generation),
            claim.PayloadFingerprint);
        Assert.Equal(
            AnalysisJobOperationFingerprint.LeaseRenewal(
                renewalTransitionId,
                JobId,
                1,
                ownerId,
                ownershipToken,
                ObservedAt,
                ObservedAt.AddMinutes(1),
                authorization,
                generation),
            renewal.PayloadFingerprint);
        AssertInvalidJob(() =>
            _ = new AnalysisClaimNextRequest(
                Guid.NewGuid(),
                Guid.NewGuid(),
                ownerId,
                ownershipToken,
                ObservedAt,
                ObservedAt.AddMinutes(1),
                authorization,
                generation));
        AssertInvalidJob(() =>
            _ = new AnalysisLeaseRenewalRequest(
                Guid.NewGuid(),
                JobId,
                1,
                ownerId,
                ownershipToken,
                ObservedAt,
                ObservedAt,
                authorization,
                generation));
        AssertInvalidJob(() =>
            _ = new AnalysisLeaseRenewalRequest(
                Guid.NewGuid(),
                JobId,
                1,
                ownerId,
                ownershipToken,
                ObservedAt,
                ObservedAt.AddMinutes(1),
                authorization,
                SourceGeneration(Guid.NewGuid())));
    }

    [Fact]
    public void Renew_claim_preserves_acquisition_identity_and_only_extends_unexpired_lease()
    {
        ActiveJob running = RunningJob(ContentOnlyOcrIntent());
        AnalysisJobClaim oldClaim = running.Claim;
        var renewedClaim = new AnalysisJobClaim(
            oldClaim.OwnerId,
            oldClaim.OwnershipToken,
            oldClaim.ClaimedAtUtc,
            oldClaim.ExpiresAtUtc.AddMinutes(5));

        AnalysisJob renewed = AnalysisJobStateMachine.Apply(
            running.Job,
            Transition(
                running.Job,
                AnalysisJobTransitionKind.RenewClaim,
                ObservedAt.AddSeconds(3),
                newClaim: renewedClaim));

        Assert.Equal(running.Job.State, renewed.State);
        Assert.Equal(oldClaim.ClaimedAtUtc, renewed.Claim!.ClaimedAtUtc);
        Assert.Equal(
            oldClaim.OwnerId,
            renewed.Claim.OwnerId);
        Assert.Equal(
            oldClaim.OwnershipToken,
            renewed.Claim.OwnershipToken);
        Assert.True(
            renewed.Claim.ExpiresAtUtc
            > oldClaim.ExpiresAtUtc);
        AssertInvalidTransition(() =>
            _ = AnalysisJobStateMachine.Apply(
                running.Job,
                Transition(
                    running.Job,
                    AnalysisJobTransitionKind.RenewClaim,
                    ObservedAt.AddSeconds(3),
                    newClaim: new AnalysisJobClaim(
                        Guid.NewGuid(),
                        oldClaim.OwnershipToken,
                        oldClaim.ClaimedAtUtc,
                        oldClaim.ExpiresAtUtc.AddMinutes(5)))));
        AssertInvalidTransition(() =>
            _ = AnalysisJobStateMachine.Apply(
                running.Job,
                Transition(
                    running.Job,
                    AnalysisJobTransitionKind.RenewClaim,
                    ObservedAt.AddSeconds(3),
                    newClaim: new AnalysisJobClaim(
                        oldClaim.OwnerId,
                        oldClaim.OwnershipToken,
                        oldClaim.ClaimedAtUtc.AddTicks(1),
                        oldClaim.ExpiresAtUtc.AddMinutes(5)))));
        AssertInvalidTransition(() =>
            _ = AnalysisJobStateMachine.Apply(
                running.Job,
                Transition(
                    running.Job,
                    AnalysisJobTransitionKind.RenewClaim,
                    ObservedAt.AddSeconds(3),
                    newClaim: new AnalysisJobClaim(
                        oldClaim.OwnerId,
                        oldClaim.OwnershipToken,
                        oldClaim.ClaimedAtUtc,
                        oldClaim.ExpiresAtUtc))));
        AssertInvalidTransition(() =>
            _ = AnalysisJobStateMachine.Apply(
                running.Job,
                Transition(
                    running.Job,
                    AnalysisJobTransitionKind.RenewClaim,
                    oldClaim.ExpiresAtUtc,
                    newClaim: new AnalysisJobClaim(
                        oldClaim.OwnerId,
                        oldClaim.OwnershipToken,
                        oldClaim.ClaimedAtUtc,
                        oldClaim.ExpiresAtUtc.AddMinutes(5)))));
    }

    [Fact]
    public void Expired_restored_claim_is_historical_evidence_but_cannot_start()
    {
        AnalysisIntentIdentity intent = ContentOnlyOcrIntent();
        var claim = new AnalysisJobClaim(
            Guid.NewGuid(),
            Guid.NewGuid(),
            ObservedAt,
            ObservedAt.AddMinutes(1));
        AnalysisJob restored = AnalysisJob.Restore(
            JobId,
            intent,
            AnalysisJobState.Claimed,
            revision: 1,
            attempt: 1,
            claim,
            artifactId: null,
            reasonCode: null,
            ObservedAt,
            ObservedAt.AddSeconds(1));

        Assert.Same(claim, restored.Claim);
        AssertInvalidTransition(() =>
            _ = AnalysisJobStateMachine.Apply(
                restored,
                Transition(
                    restored,
                    AnalysisJobTransitionKind.Start,
                    claim.ExpiresAtUtc)));
    }

    [Fact]
    public void Mark_stale_only_replaces_allowed_nonterminal_states()
    {
        AnalysisIntentIdentity intent = ContentOnlyOcrIntent();
        AnalysisJob queued = QueuedJob(intent);
        AnalysisJob staleQueued = AnalysisJobStateMachine.Apply(
            queued,
            Transition(
                queued,
                AnalysisJobTransitionKind.MarkStale,
                ObservedAt.AddSeconds(1),
                reason: "source stale"));
        ActiveJob running = RunningJob(intent);
        AnalysisJob staleRunning = AnalysisJobStateMachine.Apply(
            running.Job,
            Transition(
                running.Job,
                AnalysisJobTransitionKind.MarkStale,
                ObservedAt.AddSeconds(3),
                reason: "source stale"));
        AnalysisJob interrupted = AnalysisJobStateMachine.Apply(
            running.Job,
            Transition(
                running.Job,
                AnalysisJobTransitionKind.Interrupt,
                ObservedAt.AddSeconds(3),
                reason: "restart"));
        AnalysisJob staleInterrupted = AnalysisJobStateMachine.Apply(
            interrupted,
            Transition(
                interrupted,
                AnalysisJobTransitionKind.MarkStale,
                ObservedAt.AddSeconds(4),
                reason: "source stale"));

        Assert.Equal(AnalysisJobState.Stale, staleQueued.State);
        Assert.True(staleQueued.IsTerminal);
        Assert.Equal(AnalysisJobState.Stale, staleRunning.State);
        Assert.Equal(
            AnalysisJobState.Stale,
            staleInterrupted.State);
        Assert.Null(staleRunning.Claim);
        Assert.Equal(
            "source stale",
            staleRunning.ReasonCode);

        AnalysisJob completed = AnalysisJobStateMachine.Apply(
            running.Job,
            Transition(
                running.Job,
                AnalysisJobTransitionKind.Complete,
                ObservedAt.AddSeconds(3),
                artifactId: Guid.NewGuid()));
        AssertInvalidTransition(() =>
            _ = AnalysisJobStateMachine.Apply(
                completed,
                Transition(
                    completed,
                    AnalysisJobTransitionKind.MarkStale,
                    ObservedAt.AddSeconds(4),
                    reason: "late stale")));
        AnalysisArtifact machine = Artifact(
            jobId: completed.JobId);
        AnalysisArtifact staleMachine = machine.MarkStale(
            "source changed later",
            ObservedAt.AddSeconds(4));
        Assert.Equal(
            AnalysisJobState.Completed,
            completed.State);
        Assert.Equal(
            AnalysisArtifactState.Stale,
            staleMachine.State);
        AnalysisJob unknown = AnalysisJob.Restore(
            JobId,
            intent,
            AnalysisJobState.Unknown,
            revision: 1,
            attempt: 1,
            claim: null,
            artifactId: null,
            reasonCode: "unknown",
            ObservedAt,
            ObservedAt);
        AssertInvalidTransition(() =>
            _ = AnalysisJobStateMachine.Apply(
                unknown,
                Transition(
                    unknown,
                    AnalysisJobTransitionKind.MarkStale,
                    ObservedAt.AddSeconds(1),
                    reason: "must not guess")));
    }

    [Fact]
    public void Start_and_resume_requests_require_exact_current_admission_shape()
    {
        AnalysisIntentIdentity intent = ContentOnlyOcrIntent();
        ActiveJob running = RunningJob(intent);
        AnalysisJobTransition start = Transition(
            running.Job,
            AnalysisJobTransitionKind.Start,
            ObservedAt.AddSeconds(3));
        AnalysisGrantValidationRequest authorization =
            GrantValidationRequest(
                Target(),
                intent.Locator,
                AnalysisCapability.Ocr);
        AnalysisGrantSourceGeneration generation =
            SourceGeneration();

        var startRequest = new AnalysisStartRequest(
            start,
            authorization,
            generation);
        Assert.Same(start, startRequest.Transition);
        Assert.Equal(
            AnalysisJobOperationFingerprint.Start(
                start,
                authorization,
                generation),
            startRequest.PayloadFingerprint);
        AssertInvalidJob(() =>
            _ = new AnalysisStartRequest(
                start with
                {
                    Kind = AnalysisJobTransitionKind.Interrupt
                },
                authorization,
                generation));
        AssertInvalidJob(() =>
            _ = new AnalysisStartRequest(
                start with
                {
                    NewClaim = running.Claim
                },
                authorization,
                generation));
        AssertInvalidJob(() =>
            _ = new AnalysisStartRequest(
                start,
                authorization,
                SourceGeneration(Guid.NewGuid())));

        AnalysisJob interrupted = AnalysisJobStateMachine.Apply(
            running.Job,
            Transition(
                running.Job,
                AnalysisJobTransitionKind.Interrupt,
                ObservedAt.AddSeconds(3),
                reason: "restart"));
        AnalysisJobTransition resume = Transition(
            interrupted,
            AnalysisJobTransitionKind.Resume,
            ObservedAt.AddSeconds(4));
        var resumeRequest = new AnalysisResumeRequest(
            resume,
            authorization,
            generation);
        Assert.Same(resume, resumeRequest.Transition);
        Assert.Equal(
            AnalysisJobOperationFingerprint.Resume(
                resume,
                authorization,
                generation),
            resumeRequest.PayloadFingerprint);
        AssertInvalidJob(() =>
            _ = new AnalysisResumeRequest(
                start,
                authorization,
                generation));
        AssertInvalidJob(() =>
            _ = new AnalysisResumeRequest(
                resume with
                {
                    NewClaim = running.Claim
                },
                authorization,
                generation));
    }

    [Fact]
    public void Control_authority_is_scoped_and_independent_from_content_grant()
    {
        AnalysisIntentIdentity intent = ContentOnlyOcrIntent();
        AnalysisJob queued = QueuedJob(intent);
        AnalysisJobTransition stop = Transition(
            queued,
            AnalysisJobTransitionKind.CancelQueued,
            ObservedAt.AddSeconds(1),
            reason: "stop");
        var authority = new AnalysisJobControlAuthority(
            Guid.NewGuid(),
            SpaceId,
            queued.JobId,
            AnalysisJobControlPurpose.Cancel,
            authorityRevision: 1,
            ObservedAt,
            ObservedAt.AddMinutes(1));
        var controlled = new AnalysisJobControlRequest(
            stop,
            authority);

        Assert.Same(stop, controlled.Transition);
        Assert.Same(authority, controlled.Authority);
        Assert.Equal(
            AnalysisJobOperationFingerprint.Control(
                stop,
                authority),
            controlled.PayloadFingerprint);
        AssertInvalidJob(() =>
            _ = new AnalysisJobControlRequest(
                stop with
                {
                    RecordedAtUtc = authority.ExpiresAtUtc
                },
                authority));
        AssertInvalidJob(() =>
            _ = new AnalysisJobControlRequest(
                stop,
                new AnalysisJobControlAuthority(
                    Guid.NewGuid(),
                    SpaceId,
                    Guid.NewGuid(),
                    AnalysisJobControlPurpose.Cancel,
                    1,
                    ObservedAt,
                    ObservedAt.AddMinutes(1))));
        AssertInvalidJob(() =>
            _ = new AnalysisJobControlRequest(
                stop,
                new AnalysisJobControlAuthority(
                    Guid.NewGuid(),
                    SpaceId,
                    queued.JobId,
                    AnalysisJobControlPurpose.MarkStale,
                    1,
                    ObservedAt,
                    ObservedAt.AddMinutes(1))));
    }

    [Fact]
    public void Grant_persistence_and_revoke_requests_require_exact_generation_and_cas_sequence()
    {
        AnalysisGrant grant = Grant();
        AnalysisGrantSourceGeneration generation =
            SourceGeneration();
        var record = new AnalysisGrantPersistenceRecord(
            grant,
            generation,
            createdAtUtc: ObservedAt,
            revokedAtUtc: null,
            revocationId: null);
        var create = new AnalysisGrantCreateRequest(
            grant,
            generation,
            ObservedAt);
        var revoke = new AnalysisGrantRevokeRequest(
            Guid.NewGuid(),
            grant.GrantId,
            expectedAuthorizationRevision: 0,
            expectedRevocationGeneration: 0,
            nextRevocationGeneration: 1,
            ObservedAt.AddMinutes(1));

        Assert.Same(grant, record.Grant);
        Assert.Same(generation, record.SourceGeneration);
        Assert.Same(grant, create.Grant);
        Assert.Equal(1, revoke.NextRevocationGeneration);
        AssertInvalidGrant(() =>
            _ = new AnalysisGrantPersistenceRecord(
                grant,
                SourceGeneration(Guid.NewGuid()),
                ObservedAt,
                null,
                null));
        AssertInvalidGrant(() =>
            _ = new AnalysisGrantPersistenceRecord(
                grant,
                generation,
                ObservedAt,
                revokedAtUtc: ObservedAt.AddMinutes(-1),
                revocationId: Guid.NewGuid()));
        AssertInvalidGrant(() =>
            _ = new AnalysisGrantCreateRequest(
                grant,
                SourceGeneration(Guid.NewGuid()),
                ObservedAt));
        AssertInvalidGrant(() =>
            _ = new AnalysisGrantRevokeRequest(
                Guid.NewGuid(),
                grant.GrantId,
                0,
                0,
                nextRevocationGeneration: 2,
                ObservedAt.AddMinutes(1)));
    }

    [Fact]
    public void Transition_fingerprint_covers_the_complete_payload()
    {
        AnalysisJob job = QueuedJob(ContentOnlyOcrIntent());
        AnalysisJobTransition transition = Transition(
            job,
            AnalysisJobTransitionKind.CancelQueued,
            ObservedAt.AddSeconds(1),
            reason: "user");

        string fingerprint =
            AnalysisJobTransitionFingerprint.Compute(
                transition);
        Assert.Matches("^[0-9A-F]{64}$", fingerprint);
        Assert.Equal(
            fingerprint,
            AnalysisJobTransitionFingerprint.Compute(
                transition));
        Assert.NotEqual(
            fingerprint,
            AnalysisJobTransitionFingerprint.Compute(
                transition with
                {
                    ReasonCode = "different"
                }));
        Assert.NotEqual(
            fingerprint,
            AnalysisJobTransitionFingerprint.Compute(
                transition with
                {
                    ExpectedRevision = 99
                }));
        Assert.NotEqual(
            fingerprint,
            AnalysisJobTransitionFingerprint.Compute(
                transition with
                {
                    TransitionId = Guid.NewGuid()
                }));
    }

    [Fact]
    public void Operation_fingerprint_is_stable_and_binds_auth_generation_and_namespace()
    {
        AnalysisTargetIdentity target = Target();
        AnalysisIntentIdentity intent = ContentOnlyOcrIntent();
        AnalysisJobRequest request = Request(intent);
        AnalysisGrantValidationRequest firstAuthorization =
            GrantValidationRequest(
                target,
                intent.Locator,
                AnalysisCapability.Ocr,
                ObservedAt);
        AnalysisGrantValidationRequest laterAuthorization =
            firstAuthorization with
            {
                EvaluatedAtUtc = ObservedAt.AddMinutes(1)
            };
        AnalysisGrantSourceGeneration generation =
            SourceGeneration();
        Guid claimTransitionId = Guid.NewGuid();
        Guid ownerId = Guid.NewGuid();
        Guid ownershipToken = Guid.NewGuid();
        string firstClaim = AnalysisJobOperationFingerprint.ClaimNext(
            claimTransitionId,
            SpaceId,
            ownerId,
            ownershipToken,
            ObservedAt,
            ObservedAt.AddMinutes(5),
            firstAuthorization,
            generation);
        string laterReadClaim =
            AnalysisJobOperationFingerprint.ClaimNext(
                claimTransitionId,
                SpaceId,
                ownerId,
                ownershipToken,
                ObservedAt,
                ObservedAt.AddMinutes(5),
                laterAuthorization,
                generation);
        string changedGrant =
            AnalysisJobOperationFingerprint.ClaimNext(
                claimTransitionId,
                SpaceId,
                ownerId,
                ownershipToken,
                ObservedAt,
                ObservedAt.AddMinutes(5),
                firstAuthorization with
                {
                    GrantId = Guid.NewGuid()
                },
                generation);
        string changedGeneration =
            AnalysisJobOperationFingerprint.ClaimNext(
                claimTransitionId,
                SpaceId,
                ownerId,
                ownershipToken,
                ObservedAt,
                ObservedAt.AddMinutes(5),
                firstAuthorization,
                new AnalysisGrantSourceGeneration(
                    SpaceId,
                    2,
                    2,
                    1));

        Assert.Matches("^[0-9A-F]{64}$", firstClaim);
        Assert.Equal(firstClaim, laterReadClaim);
        Assert.NotEqual(firstClaim, changedGrant);
        Assert.NotEqual(firstClaim, changedGeneration);

        AnalysisJob job = QueuedJob(intent);
        AnalysisJobTransition start = Transition(
            job,
            AnalysisJobTransitionKind.Start,
            ObservedAt.AddSeconds(1));
        string startPayload =
            AnalysisJobOperationFingerprint.Start(
                start,
                firstAuthorization,
                generation);
        Assert.Equal(
            startPayload,
            AnalysisJobOperationFingerprint.Start(
                start,
                laterAuthorization,
                generation));
        Assert.NotEqual(
            startPayload,
            AnalysisJobOperationFingerprint.Resume(
                start,
                firstAuthorization,
                generation));
        Assert.NotEqual(
            startPayload,
            AnalysisJobOperationFingerprint.Start(
                start,
                firstAuthorization with
                {
                    GrantId = Guid.NewGuid()
                },
                generation));
        Assert.NotEqual(
            startPayload,
            AnalysisJobOperationFingerprint.Start(
                start,
                firstAuthorization,
                new AnalysisGrantSourceGeneration(
                    SpaceId,
                    2,
                    2,
                    1)));
    }

    [Fact]
    public void Control_and_publication_fingerprint_bind_their_extra_effect_inputs()
    {
        AnalysisIntentIdentity intent = ContentOnlyOcrIntent();
        ActiveJob running = RunningJob(intent);
        AnalysisArtifact artifact = Artifact(
            jobId: running.Job.JobId);
        AnalysisJobTransition complete = Transition(
            running.Job,
            AnalysisJobTransitionKind.Complete,
            ObservedAt.AddSeconds(3));
        Assert.Null(complete.ArtifactId);
        AnalysisGrantValidationRequest authorization =
            GrantValidationRequest(
                Target(),
                intent.Locator,
                AnalysisCapability.Ocr);
        AnalysisGrantSourceGeneration generation =
            SourceGeneration();
        string manualFingerprint =
            AnalysisManualStateFingerprint.Compute(
                ManualScope(
                    kind: AnalysisArtifactKind.OcrText),
                null);
        AnalysisJobTransition stop = Transition(
            QueuedJob(intent),
            AnalysisJobTransitionKind.CancelQueued,
            ObservedAt.AddSeconds(1),
            reason: "stop");
        var authority = new AnalysisJobControlAuthority(
            Guid.NewGuid(),
            SpaceId,
            JobId,
            AnalysisJobControlPurpose.Cancel,
            1,
            ObservedAt,
            ObservedAt.AddMinutes(1));
        string publicationFingerprint =
            AnalysisJobOperationFingerprint.Publication(
                artifact,
                complete,
                authorization,
                generation,
                manualFingerprint);
        string controlFingerprint =
            AnalysisJobOperationFingerprint.Control(
                stop,
                authority);
        AnalysisArtifact changedArtifact = Artifact(
            jobId: running.Job.JobId,
            payload: "{\"text\":\"changed\"}");

        Assert.Equal(
            publicationFingerprint,
            AnalysisJobOperationFingerprint.Publication(
                artifact,
                complete,
                authorization with
                {
                    EvaluatedAtUtc =
                        authorization.EvaluatedAtUtc.AddMinutes(1)
                },
                generation,
                manualFingerprint));
        Assert.NotEqual(
            publicationFingerprint,
            AnalysisJobOperationFingerprint.Publication(
                artifact,
                complete,
                authorization,
                generation,
                ChangedFingerprint(manualFingerprint)));
        Assert.NotEqual(
            publicationFingerprint,
            AnalysisJobOperationFingerprint.Publication(
                changedArtifact,
                complete,
                authorization,
                generation,
                manualFingerprint));
        Assert.Equal(
            controlFingerprint,
            AnalysisJobOperationFingerprint.Control(
                stop,
                authority));
        Assert.NotEqual(
            controlFingerprint,
            AnalysisJobOperationFingerprint.Control(
                stop,
                new AnalysisJobControlAuthority(
                    Guid.NewGuid(),
                    SpaceId,
                    JobId,
                    AnalysisJobControlPurpose.Cancel,
                    authorityRevision: 2,
                    ObservedAt,
                    ObservedAt.AddMinutes(1))));
    }

    [Fact]
    public void Publication_key_is_full_tuple_and_parent_order_independent()
    {
        AnalysisArtifact first = Artifact(
            parents:
            [
                Guid.Parse("AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA"),
                Guid.Parse("BBBBBBBB-BBBB-BBBB-BBBB-BBBBBBBBBBBB")
            ]);
        AnalysisArtifact reordered = Artifact(
            artifactId: Guid.NewGuid(),
            parents:
            [
                Guid.Parse("BBBBBBBB-BBBB-BBBB-BBBB-BBBBBBBBBBBB"),
                Guid.Parse("AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA")
            ]);
        AnalysisArtifact changedPayload = Artifact(
            artifactId: Guid.NewGuid(),
            payload: "{\"text\":\"changed\"}");
        AnalysisArtifact changedParents = Artifact(
            artifactId: Guid.NewGuid(),
            parents:
            [
                Guid.Parse("CCCCCCCC-CCCC-CCCC-CCCC-CCCCCCCCCCCC")
            ]);
        AnalysisArtifact superseding = Artifact(
            artifactId: Guid.NewGuid(),
            supersedesArtifactId:
                Guid.Parse("DDDDDDDD-DDDD-DDDD-DDDD-DDDDDDDDDDDD"));

        AnalysisArtifactPublicationKey firstKey =
            AnalysisArtifactPublicationKey.From(first);
        AnalysisArtifactPublicationKey reorderedKey =
            AnalysisArtifactPublicationKey.From(reordered);
        AnalysisArtifactPublicationKey changedKey =
            AnalysisArtifactPublicationKey.From(changedPayload);
        AnalysisArtifactPublicationKey changedParentKey =
            AnalysisArtifactPublicationKey.From(changedParents);
        AnalysisArtifactPublicationKey supersedingKey =
            AnalysisArtifactPublicationKey.From(superseding);

        Assert.Equal(firstKey.Fingerprint, reorderedKey.Fingerprint);
        Assert.Equal(
            first.ParentArtifactIds,
            reorderedKey.ParentArtifactIds);
        Assert.NotEqual(firstKey.Fingerprint, changedKey.Fingerprint);
        Assert.NotEqual(
            firstKey.Fingerprint,
            changedParentKey.Fingerprint);
        Assert.NotEqual(
            firstKey.Fingerprint,
            supersedingKey.Fingerprint);
        Assert.NotEqual(first.ArtifactId, reordered.ArtifactId);
    }

    [Fact]
    public void Publication_record_preserves_creator_while_the_tuple_can_be_shared()
    {
        Guid creatorJobId = Guid.NewGuid();
        Guid consumingJobId = Guid.NewGuid();
        AnalysisArtifact existing = Artifact(
            artifactId: Guid.NewGuid(),
            jobId: creatorJobId,
            parents: []);
        AnalysisArtifact candidate = Artifact(
            artifactId: Guid.NewGuid(),
            jobId: consumingJobId,
            parents: []);
        string manualFingerprint =
            AnalysisManualStateFingerprint.Compute(
                ManualScope(
                    kind: AnalysisArtifactKind.OcrText),
                null);
        var creatorPublication =
            new AnalysisArtifactPublicationRecord(
                existing,
                manualFingerprint,
                ObservedAt.AddMinutes(1));
        var selectedExisting =
            new AnalysisArtifactPublicationRecord(
                existing,
                manualFingerprint,
                ObservedAt.AddMinutes(2));

        Assert.Equal(
            AnalysisArtifactPublicationKey.From(candidate)
                .Fingerprint,
            creatorPublication.Key.Fingerprint);
        Assert.Equal(
            creatorPublication.Key.Fingerprint,
            selectedExisting.Key.Fingerprint);
        Assert.Equal(
            creatorJobId,
            creatorPublication.CreatorJobId);
        Assert.Equal(
            manualFingerprint,
            creatorPublication.ManualStateFingerprint);
        Assert.Equal(
            ObservedAt.AddMinutes(1),
            creatorPublication.PublishedAtUtc);
        Assert.NotEqual(existing.ArtifactId, candidate.ArtifactId);
        Assert.NotEqual(creatorJobId, consumingJobId);
        AssertInvalidArtifact(() =>
            _ = new AnalysisArtifactPublicationRecord(
                existing,
                manualFingerprint,
                existing.GeneratedAtUtc.AddTicks(-1)));
    }

    [Fact]
    public void Manual_state_fingerprint_is_canonical_and_scope_bound()
    {
        AnalysisManualScope scope =
            ManualScope();
        var head = new AnalysisManualHead(
            scope,
            revision: 1,
            Guid.NewGuid());
        var same = new AnalysisManualHead(
            scope,
            revision: 1,
            head.RevisionId);
        AnalysisManualScope otherScope =
            ManualScope(assetId: Guid.NewGuid());
        var otherHead = new AnalysisManualHead(
            otherScope,
            revision: 1,
            head.RevisionId);

        Assert.Equal(
            AnalysisManualStateFingerprint.Compute(
                scope,
                head),
            AnalysisManualStateFingerprint.Compute(
                scope,
                same));
        Assert.NotEqual(
            AnalysisManualStateFingerprint.Compute(
                scope,
                head),
            AnalysisManualStateFingerprint.Compute(
                scope,
                null));
        AssertInvalidManual(() =>
            _ = AnalysisManualStateFingerprint.Compute(
                scope,
                otherHead));
        AssertInvalidManual(() =>
            _ = new AnalysisManualHead(
                scope,
                revision: 0,
                Guid.NewGuid()));
        AssertInvalidManual(() =>
            _ = new AnalysisManualHead(
                scope,
                revision: 1,
                Guid.Empty));
    }

    [Fact]
    public void Publication_request_requires_complete_transition_current_source_and_manual_head()
    {
        AnalysisIntentIdentity intent = ContentOnlyOcrIntent();
        ActiveJob running = RunningJob(intent);
        AnalysisArtifact artifact = Artifact(
            jobId: running.Job.JobId);
        AnalysisJobTransition complete = Transition(
            running.Job,
            AnalysisJobTransitionKind.Complete,
            ObservedAt.AddSeconds(3));
        Assert.Null(complete.ArtifactId);
        AnalysisGrantValidationRequest authorization =
            GrantValidationRequest(
                Target(),
                intent.Locator,
                AnalysisCapability.Ocr);
        AnalysisGrantSourceGeneration generation =
            SourceGeneration();
        string manualFingerprint =
            AnalysisManualStateFingerprint.Compute(
                ManualScope(
                    kind: AnalysisArtifactKind.OcrText),
                null);
        var request = new AnalysisArtifactPublicationRequest(
            artifact,
            complete,
            authorization,
            generation,
            manualFingerprint);
        var retriedRequest = new AnalysisArtifactPublicationRequest(
            artifact,
            complete,
            authorization,
            generation,
            manualFingerprint);

        Assert.Same(artifact, request.Artifact);
        Assert.Same(complete, request.CompleteTransition);
        Assert.Equal(complete.TransitionId, request.OperationId);
        Assert.NotEqual(Guid.Empty, request.OperationId);
        Assert.Equal(request.OperationId, retriedRequest.OperationId);
        Assert.Equal(
            request.PayloadFingerprint,
            retriedRequest.PayloadFingerprint);
        Assert.Matches(
            "^[0-9A-F]{64}$",
            request.PayloadFingerprint);
        Assert.Equal(
            AnalysisJobOperationFingerprint.Publication(
                artifact,
                complete,
                authorization,
                generation,
                manualFingerprint),
            request.PayloadFingerprint);
        AssertInvalidArtifact(() =>
            _ = new AnalysisArtifactPublicationRequest(
                artifact,
                complete with
                {
                    Kind = AnalysisJobTransitionKind.MarkStale
                },
                authorization,
                generation,
                manualFingerprint));
        AssertInvalidArtifact(() =>
            _ = new AnalysisArtifactPublicationRequest(
                artifact,
                complete with
                {
                    TransitionId = Guid.Empty
                },
                authorization,
                generation,
                manualFingerprint));
        AssertInvalidArtifact(() =>
            _ = new AnalysisArtifactPublicationRequest(
                artifact,
                complete with
                {
                    ArtifactId = Guid.NewGuid()
                },
                authorization,
                generation,
                manualFingerprint));
        AssertInvalidArtifact(() =>
            _ = new AnalysisArtifactPublicationRequest(
                artifact,
                complete,
                authorization,
                SourceGeneration(Guid.NewGuid()),
                manualFingerprint));
        AssertInvalidArtifact(() =>
            _ = new AnalysisArtifactPublicationRequest(
                artifact,
                complete,
                authorization,
                generation,
                "not-a-fingerprint"));
    }

    [Fact]
    public void Publication_result_binds_the_selected_artifact_and_typed_failure()
    {
        AnalysisIntentIdentity intent = ContentOnlyOcrIntent();
        ActiveJob running = RunningJob(intent);
        Guid creatorJobId = Guid.NewGuid();
        AnalysisArtifact existing = Artifact(
            jobId: creatorJobId,
            parents: []);
        AnalysisArtifact candidate = Artifact(
            jobId: running.Job.JobId,
            parents: []);
        string manualFingerprint =
            AnalysisManualStateFingerprint.Compute(
                ManualScope(
                    kind: AnalysisArtifactKind.OcrText),
                null);
        var publication =
            new AnalysisArtifactPublicationRecord(
                existing,
                manualFingerprint,
                existing.GeneratedAtUtc);
        AnalysisJob completed = AnalysisJobStateMachine.Apply(
            running.Job,
            Transition(
                running.Job,
                AnalysisJobTransitionKind.Complete,
                ObservedAt.AddSeconds(4),
                artifactId: existing.ArtifactId));
        AnalysisJobRequest jobRequest = Request(intent);
        var completedSnapshot = new AnalysisJobSnapshot(
            jobRequest,
            completed,
            AuthorizationBinding(),
            AuthorizedRequest(
                jobRequest,
                Target(),
                AnalysisCapability.Ocr,
                SourceGeneration()).EffectFingerprint);
        AnalysisArtifactPublishResult result =
            AnalysisArtifactPublishResult.Completed(
                AnalysisArtifactPublishStatus.ExistingSameTuple,
                publication,
                completedSnapshot);

        Assert.Equal(
            AnalysisArtifactPublishStatus.ExistingSameTuple,
            result.Status);
        Assert.Same(publication, result.Publication);
        Assert.Same(completedSnapshot, result.Job);
        Assert.Null(result.ReasonCode);
        AnalysisArtifactPublicationRecord resultPublication =
            Assert.IsType<AnalysisArtifactPublicationRecord>(
                result.Publication);
        AnalysisJobSnapshot resultJob =
            Assert.IsType<AnalysisJobSnapshot>(result.Job);
        Assert.Equal(
            creatorJobId,
            resultPublication.CreatorJobId);
        Assert.Equal(
            resultPublication.Artifact.ArtifactId,
            resultJob.Job.ArtifactId);
        Assert.NotEqual(
            candidate.ArtifactId,
            resultPublication.Artifact.ArtifactId);
        AnalysisArtifactPublishResult replayed =
            AnalysisArtifactPublishResult.Completed(
                AnalysisArtifactPublishStatus.Replayed,
                publication,
                completedSnapshot);
        Assert.Equal(
            AnalysisArtifactPublishStatus.Replayed,
            replayed.Status);
        AssertInvalidArtifact(() =>
            _ = AnalysisArtifactPublishResult.Completed(
                AnalysisArtifactPublishStatus.PublishedAndCompleted,
                publication,
                completedSnapshot));

        AnalysisJob candidateSelected = AnalysisJobStateMachine.Apply(
            running.Job,
            Transition(
                running.Job,
                AnalysisJobTransitionKind.Complete,
                ObservedAt.AddSeconds(4),
                artifactId: candidate.ArtifactId));
        var candidateSnapshot = new AnalysisJobSnapshot(
            jobRequest,
            candidateSelected,
            AuthorizationBinding(),
            AuthorizedRequest(
                jobRequest,
                Target(),
                AnalysisCapability.Ocr,
                SourceGeneration()).EffectFingerprint);
        AssertInvalidArtifact(() =>
            _ = AnalysisArtifactPublishResult.Completed(
                AnalysisArtifactPublishStatus.ExistingSameTuple,
                publication,
                candidateSnapshot));

        AnalysisTargetIdentity mismatchedTarget = Target(
            assetId: Guid.NewGuid());
        AnalysisIntentIdentity mismatchedIntent = Intent(
            mismatchedTarget,
            Processor(
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256));
        ActiveJob mismatchedRunning = RunningJob(mismatchedIntent);
        AnalysisJobRequest mismatchedRequest = Request(mismatchedIntent);
        AnalysisJob mismatchedCompleted = AnalysisJobStateMachine.Apply(
            mismatchedRunning.Job,
            Transition(
                mismatchedRunning.Job,
                AnalysisJobTransitionKind.Complete,
                ObservedAt.AddSeconds(4),
                artifactId: existing.ArtifactId));
        var mismatchedSnapshot = new AnalysisJobSnapshot(
            mismatchedRequest,
            mismatchedCompleted,
            AuthorizationBinding(mismatchedTarget),
            AuthorizedRequest(
                mismatchedRequest,
                mismatchedTarget,
                AnalysisCapability.Ocr,
                SourceGeneration()).EffectFingerprint);
        Assert.Equal(
            existing.ArtifactId,
            mismatchedSnapshot.Job.ArtifactId);
        Assert.NotEqual(
            publication.Artifact.Intent,
            mismatchedSnapshot.Job.Intent);
        AssertInvalidArtifact(() =>
            _ = AnalysisArtifactPublishResult.Completed(
                AnalysisArtifactPublishStatus.ExistingSameTuple,
                publication,
                mismatchedSnapshot));

        AnalysisArtifactPublishResult failed =
            AnalysisArtifactPublishResult.Failed(
                AnalysisArtifactPublishStatus.Conflict,
                "effect mismatch");
        Assert.Null(failed.Publication);
        Assert.Null(failed.Job);
        Assert.Equal("effect mismatch", failed.ReasonCode);
        AssertInvalidArtifact(() =>
            _ = AnalysisArtifactPublishResult.Failed(
                AnalysisArtifactPublishStatus.PublishedAndCompleted,
                "not a failure"));
        AssertInvalidArtifact(() =>
            _ = AnalysisArtifactPublishResult.Failed(
                AnalysisArtifactPublishStatus.Conflict,
                " "));
    }

    [Fact]
    public void Artifact_lookup_requests_require_exact_scope_kind_and_source_generation()
    {
        AnalysisTargetIdentity target = Target();
        AnalysisIntentIdentity intent = ContentOnlyOcrIntent();
        AnalysisArtifact artifact = Artifact();
        AnalysisArtifactPublicationKey key =
            AnalysisArtifactPublicationKey.From(artifact);
        AnalysisGrantValidationRequest authorization =
            GrantValidationRequest(
                target,
                intent.Locator,
                AnalysisCapability.Ocr);
        AnalysisGrantSourceGeneration generation =
            SourceGeneration();
        string manualFingerprint =
            AnalysisManualStateFingerprint.Compute(
                ManualScope(
                    kind: AnalysisArtifactKind.OcrText),
                null);

        var lookup = new AnalysisAuthorizedArtifactLookupRequest(
            key,
            authorization,
            generation,
            manualFingerprint);
        var fresh = new AnalysisAuthorizedFreshArtifactRequest(
            JobId,
            AnalysisArtifactKind.OcrText,
            authorization,
            generation,
            manualFingerprint);
        var byIntent = new AnalysisAuthorizedIntentArtifactRequest(
            intent,
            AnalysisArtifactKind.OcrText,
            authorization,
            generation,
            manualFingerprint);
        Assert.Same(key, lookup.Key);
        Assert.Equal(AnalysisArtifactKind.OcrText, fresh.Kind);
        Assert.Same(intent, byIntent.Intent);
        AssertInvalidArtifact(() =>
            _ = new AnalysisAuthorizedArtifactLookupRequest(
                key,
                authorization,
                SourceGeneration(Guid.NewGuid()),
                manualFingerprint));
        AssertInvalidArtifact(() =>
            _ = new AnalysisAuthorizedArtifactLookupRequest(
                key,
                authorization,
                generation,
                "not-a-fingerprint"));
        AssertInvalidArtifact(() =>
            _ = new AnalysisAuthorizedFreshArtifactRequest(
                JobId,
                (AnalysisArtifactKind)99,
                authorization,
                generation,
                manualFingerprint));
        AssertInvalidArtifact(() =>
            _ = new AnalysisAuthorizedFreshArtifactRequest(
                JobId,
                AnalysisArtifactKind.OcrText,
                authorization,
                generation,
                "not-a-fingerprint"));
        AssertInvalidArtifact(() =>
            _ = new AnalysisAuthorizedIntentArtifactRequest(
                intent,
                AnalysisArtifactKind.MetadataTagCandidates,
                authorization,
                generation,
                manualFingerprint));
        AssertInvalidArtifact(() =>
            _ = new AnalysisAuthorizedIntentArtifactRequest(
                intent,
                AnalysisArtifactKind.OcrText,
                authorization,
                generation,
                "not-a-fingerprint"));
        Assert.Equal(
            manualFingerprint,
            lookup.ExpectedManualStateFingerprint);
        Assert.Equal(
            manualFingerprint,
            fresh.ExpectedManualStateFingerprint);
        Assert.Equal(
            manualFingerprint,
            byIntent.ExpectedManualStateFingerprint);
        AnalysisManualScope manualScope = ManualScope(
            kind: AnalysisArtifactKind.OcrText);
        string changedManualFingerprint =
            AnalysisManualStateFingerprint.Compute(
                manualScope,
                new AnalysisManualHead(
                    manualScope,
                    1,
                    Guid.NewGuid()));
        var changedManual = new AnalysisAuthorizedArtifactLookupRequest(
            key,
            authorization,
            generation,
            changedManualFingerprint);
        Assert.NotEqual(
            manualFingerprint,
            changedManual.ExpectedManualStateFingerprint);
    }

    [Fact]
    public void Manual_append_requires_exact_head_and_next_revision()
    {
        AnalysisManualRevision first =
            ManualRevision(revision: 1);
        AnalysisManualRevision second =
            ManualRevision(revision: 2);
        AnalysisManualAppendRequest initial =
            new(
                first,
                expectedHeadRevision: 0,
                expectedHeadRevisionId: null);
        AnalysisManualAppendRequest next =
            new(
                second,
                expectedHeadRevision: 1,
                expectedHeadRevisionId: first.RevisionId);

        Assert.Same(first, initial.Revision);
        Assert.Equal(1, next.ExpectedHeadRevision);
        AssertInvalidManual(() =>
            _ = new AnalysisManualAppendRequest(
                first,
                0,
                Guid.NewGuid()));
        AssertInvalidManual(() =>
            _ = new AnalysisManualAppendRequest(
                second,
                2,
                first.RevisionId));
        AssertInvalidManual(() =>
            _ = new AnalysisManualAppendRequest(
                second,
                1,
                expectedHeadRevisionId: null));
    }

    [Fact]
    public void Artifact_state_change_requires_fresh_revision_and_unavailable_target()
    {
        var request = new AnalysisArtifactStateChangeRequest(
            Guid.NewGuid(),
            Guid.NewGuid(),
            expectedRevision: 1,
            targetState: AnalysisArtifactState.Stale,
            reason: "content changed",
            updatedAtUtc: ObservedAt.AddMinutes(1));
        Assert.Equal(
            AnalysisArtifactState.Stale,
            request.TargetState);
        AssertInvalidArtifact(() =>
            _ = new AnalysisArtifactStateChangeRequest(
                Guid.NewGuid(),
                Guid.NewGuid(),
                0,
                AnalysisArtifactState.Stale,
                "content changed",
                ObservedAt.AddMinutes(1)));
        AssertInvalidArtifact(() =>
            _ = new AnalysisArtifactStateChangeRequest(
                Guid.NewGuid(),
                Guid.NewGuid(),
                1,
                AnalysisArtifactState.Fresh,
                "content changed",
                ObservedAt.AddMinutes(1)));
        AssertInvalidArtifact(() =>
            _ = new AnalysisArtifactStateChangeRequest(
                Guid.NewGuid(),
                Guid.NewGuid(),
                1,
                AnalysisArtifactState.Invalidated,
                "",
                ObservedAt.AddMinutes(1)));
    }

    [Fact]
    public void Persistence_port_surfaces_expose_atomic_and_guarded_operations()
    {
        Assert.NotNull(typeof(IAnalysisGrantPersistenceStore)
            .GetMethod("FindAsync"));
        Assert.NotNull(typeof(IAnalysisGrantPersistenceStore)
            .GetMethod("ReadCurrentSourceGenerationAsync"));
        Assert.NotNull(typeof(IAnalysisGrantPersistenceStore)
            .GetMethod("CreateAsync"));
        Assert.NotNull(typeof(IAnalysisGrantPersistenceStore)
            .GetMethod("RevokeAsync"));
        Assert.NotNull(typeof(IAnalysisJobStore)
            .GetMethod("FindAsync"));
        Assert.NotNull(typeof(IAnalysisJobStore)
            .GetMethod("FindQueuedAsync"));
        Assert.NotNull(typeof(IAnalysisJobStore)
            .GetMethod("AcceptRequestAsync"));
        Assert.NotNull(typeof(IAnalysisJobStore)
            .GetMethod("ClaimNextAsync"));
        Assert.NotNull(typeof(IAnalysisJobStore)
            .GetMethod("RenewClaimAsync"));
        Assert.NotNull(typeof(IAnalysisJobStore)
            .GetMethod("ApplyControlTransitionAsync"));
        Assert.NotNull(typeof(IAnalysisJobStore)
            .GetMethod("ReadInterruptedAsync"));
        Assert.NotNull(typeof(IAnalysisArtifactStore)
            .GetMethod("FindAsync"));
        Assert.NotNull(typeof(IAnalysisArtifactStore)
            .GetMethod("FindPublishedAsync"));
        Assert.NotNull(typeof(IAnalysisArtifactStore)
            .GetMethod("ReadByJobAsync"));
        Assert.NotNull(typeof(IAnalysisArtifactStore)
            .GetMethod("ReadFreshAsync"));
        Assert.NotNull(typeof(IAnalysisArtifactStore)
            .GetMethod("PublishAndCompleteAsync"));
        Assert.NotNull(typeof(IAnalysisArtifactStore)
            .GetMethod("ReadFreshByIntentAsync"));
        Assert.NotNull(typeof(IAnalysisArtifactStore)
            .GetMethod("ChangeStateAsync"));
        Assert.NotNull(typeof(IAnalysisManualRevisionStore)
            .GetMethod("ReadAsync"));
        Assert.NotNull(typeof(IAnalysisManualRevisionStore)
            .GetMethod("ReadHeadAsync"));
        Assert.NotNull(typeof(IAnalysisManualRevisionStore)
            .GetMethod("AppendIfHeadAsync"));
    }

    [Fact]
    public async Task Processor_context_requires_snapshot_authorization_and_current_generation_to_match()
    {
        AnalysisTargetIdentity target = Target();
        var facts = new AnalysisMetadataFacts(
            ".jpg",
            100,
            50,
            60_000,
            new DateOnly(2024, 5, 6),
            ObservedAt,
            ["Alice"],
            ["Album"],
            []);
        var input = new AnalysisMetadataRuleInput(
            target,
            facts,
            ["image", "landscape"],
            []);
        AnalysisProcessorIdentity processor =
            AnalysisMetadataRuleProcessor.ProcessorIdentity;
        string parameterFingerprint =
            AnalysisMetadataRuleParameters.ComputeFingerprint(
                input,
                AnalysisWholeAssetLocator.Instance);
        AnalysisIntentIdentity intent = Intent(
            target,
            processor,
            AnalysisWholeAssetLocator.Instance,
            parameterFingerprint);
        ActiveJob running = RunningJob(intent);
        AnalysisJobRequest request = Request(intent);
        DateTimeOffset evaluatedAtUtc =
            DateTimeOffset.UtcNow;
        AnalysisGrant grant = Grant(
            target,
            AnalysisWholeAssetLocator.Instance,
            [AnalysisCapability.MetadataRuleCandidates],
            issuedAtUtc: evaluatedAtUtc.AddMinutes(-1),
            expiresAtUtc: evaluatedAtUtc.AddMinutes(10));
        AnalysisGrantValidationRequest grantRequest =
            GrantValidationRequest(
                target,
                intent.Locator,
                AnalysisCapability.MetadataRuleCandidates,
                evaluatedAtUtc);
        AnalysisGrantValidationResult authorization =
            AnalysisGrantValidationRules.Evaluate(
                grant,
                grantRequest,
                new(
                    sourceRevision: 1,
                    revocationGeneration: 0));
        AnalysisGrantSourceGeneration generation =
            SourceGeneration();
        var binding = new AnalysisAuthorizationBinding(
            GrantId,
            target,
            generation);
        var snapshot = new AnalysisJobSnapshot(
            request,
            running.Job,
            binding,
            AnalysisAuthorizedEffectFingerprint.Compute(
                request,
                binding));
        var validContext =
            new AnalysisProcessorContext<AnalysisMetadataRuleInput>(
                snapshot,
                authorization,
                generation,
                input);

        AnalysisArtifactDraft draft =
            await AnalysisMetadataRuleProcessor.Instance
                .ProcessAsync(
                    validContext,
                    CancellationToken.None);
        Assert.Equal(
            AnalysisArtifactKind.MetadataTagCandidates,
            draft.Kind);

        AnalysisTargetIdentity lifecycleChangedTarget = Target(
            lifecycleVersion: 2);
        var lifecycleChangedInput =
            new AnalysisMetadataRuleInput(
                lifecycleChangedTarget,
                facts,
                ["image", "landscape"],
                []);
        Assert.Equal(
            parameterFingerprint,
            AnalysisMetadataRuleParameters.ComputeFingerprint(
                lifecycleChangedInput,
                AnalysisWholeAssetLocator.Instance));
        Assert.Equal(
            intent,
            Intent(
                lifecycleChangedTarget,
                processor,
                intent.Locator,
                parameterFingerprint));
        await AssertInvalidCodeAsync(
            AnalysisContractCode.InvalidGrant,
            async () =>
            {
                _ = await AnalysisMetadataRuleProcessor.Instance
                    .ProcessAsync(
                        validContext with
                        {
                            Input = lifecycleChangedInput
                        },
                        CancellationToken.None);
            });

        AnalysisMetadataRuleInput machineSourceMismatch =
            new(
                Target(sourceSha: ChangedSourceSha),
                facts,
                ["image", "landscape"],
                []);
        await AssertInvalidCodeAsync(
            AnalysisContractCode.InvalidJob,
            async () =>
            {
                _ = await AnalysisMetadataRuleProcessor.Instance
                    .ProcessAsync(
                        validContext with
                        {
                            Input = machineSourceMismatch
                        },
                        CancellationToken.None);
            });

        var staleGeneration =
            new AnalysisGrantSourceGeneration(
                SpaceId,
                sourceRevision: 2,
                restoreGeneration: generation.RestoreGeneration,
                revocationGeneration:
                    generation.RevocationGeneration);
        await AssertInvalidCodeAsync(
            AnalysisContractCode.InvalidGrant,
            async () =>
            {
                _ = await AnalysisMetadataRuleProcessor.Instance
                    .ProcessAsync(
                        validContext with
                        {
                            CurrentSourceGeneration =
                                staleGeneration
                        },
                        CancellationToken.None);
            });
    }

    private static AnalysisGrant Grant(
        AnalysisTargetIdentity? target = null,
        AnalysisLocator? locator = null,
        IReadOnlyList<AnalysisCapability>? capabilities = null,
        DateTimeOffset? issuedAtUtc = null,
        DateTimeOffset? expiresAtUtc = null)
    {
        AnalysisTargetIdentity actualTarget =
            target ?? Target();
        DateTimeOffset issued = issuedAtUtc ?? ObservedAt;
        return AnalysisGrant.Create(
            GrantId,
            actualTarget,
            locator ?? AnalysisWholeAssetLocator.Instance,
            capabilities ?? [AnalysisCapability.Ocr],
            new AnalysisGrantSource(
                AnalysisGrantSourceKind.ExplicitAssetSelection,
                "selected-asset",
                sourceRevision: 1),
            authorizationRevision: 0,
            issued,
            expiresAtUtc ?? issued.AddHours(1),
            revocationGeneration: 0);
    }

    private static AnalysisArtifact Artifact(
        Guid? artifactId = null,
        Guid? jobId = null,
        string payload = "{}",
        IEnumerable<Guid>? parents = null,
        Guid? supersedesArtifactId = null)
    {
        AnalysisArtifactDraft draft = new(
            schemaVersion: 1,
            schemaKey: "ocr",
            kind: AnalysisArtifactKind.OcrText,
            canonicalPayloadJson: payload,
            parentArtifactIds: parents ?? [],
            supersedesArtifactId: supersedesArtifactId);
        return AnalysisArtifact.Create(
            artifactId ?? Guid.NewGuid(),
            jobId ?? JobId,
            ContentOnlyOcrIntent(),
            draft,
            ObservedAt.AddSeconds(3));
    }

    private static AnalysisManualScope ManualScope(
        Guid? assetId = null,
        AnalysisLocator? locator = null,
        AnalysisArtifactKind kind =
            AnalysisArtifactKind.MetadataTagCandidates)
    {
        AnalysisTargetIdentity target =
            Target(assetId: assetId);
        return new AnalysisManualScope(
            target.SpaceId,
            target.AssetId,
            kind,
            locator ?? AnalysisWholeAssetLocator.Instance);
    }

    private static AnalysisManualRevision ManualRevision(
        long revision,
        AnalysisManualScope? scope = null)
    {
        AnalysisManualScope actualScope =
            scope ?? ManualScope();
        AnalysisTargetIdentity target = Target(
            spaceId: actualScope.SpaceId,
            assetId: actualScope.AssetId);
        return AnalysisManualRevision.Create(
            Guid.NewGuid(),
            actualScope,
            target,
            AnalysisManualRevisionKind.Correction,
            revision,
            AnalysisMetadataManualValue.Serialize("image"),
            supersedesRevisionId: null,
            excludesMachineResult: false,
            createdAtUtc: ObservedAt);
    }

    private static ActiveJob RunningJob(
        AnalysisIntentIdentity intent)
    {
        AnalysisJob queued = QueuedJob(intent);
        var claim = new AnalysisJobClaim(
            Guid.NewGuid(),
            Guid.NewGuid(),
            ObservedAt,
            ObservedAt.AddMinutes(10));
        AnalysisJob claimed = AnalysisJobStateMachine.Apply(
            queued,
            Transition(
                queued,
                AnalysisJobTransitionKind.Claim,
                ObservedAt.AddSeconds(1),
                newClaim: claim));
        AnalysisJob running = AnalysisJobStateMachine.Apply(
            claimed,
            Transition(
                claimed,
                AnalysisJobTransitionKind.Start,
                ObservedAt.AddSeconds(2)));
        return new(running, claim);
    }

    private static AnalysisJobTransition Transition(
        AnalysisJob job,
        AnalysisJobTransitionKind kind,
        DateTimeOffset recordedAtUtc,
        AnalysisJobClaim? newClaim = null,
        Guid? ownerId = null,
        Guid? ownershipToken = null,
        Guid? artifactId = null,
        string? reason = null,
        long? expectedRevision = null) =>
        new(
            Guid.NewGuid(),
            job.JobId,
            expectedRevision ?? job.Revision,
            kind,
            recordedAtUtc,
            newClaim,
            ownerId ?? job.Claim?.OwnerId,
            ownershipToken ?? job.Claim?.OwnershipToken,
            artifactId,
            reason);

    private sealed record ActiveJob(
        AnalysisJob Job,
        AnalysisJobClaim Claim);

    private static AnalysisJobRequest Request(
        AnalysisIntentIdentity intent,
        Guid? requestId = null,
        AnalysisRequestMode mode =
            AnalysisRequestMode.NewRequestOnly,
        Guid? retryOfJobId = null,
        DateTimeOffset? requestedAt = null) =>
        AnalysisJobRequest.Create(
            requestId ?? Guid.NewGuid(),
            intent,
            mode,
            retryOfJobId,
            requestedAt ?? ObservedAt);

    private static AnalysisJob QueuedJob(
        AnalysisIntentIdentity intent,
        DateTimeOffset? createdAt = null) =>
        AnalysisJob.CreateQueued(
            JobId,
            intent,
            createdAt ?? ObservedAt);

    private static AnalysisGrantSourceGeneration SourceGeneration(
        Guid? spaceId = null) =>
        new(
            spaceId ?? SpaceId,
            sourceRevision: 1,
            restoreGeneration: 1,
            revocationGeneration: 0);

    private static AnalysisAuthorizationBinding AuthorizationBinding(
        AnalysisTargetIdentity? target = null)
    {
        AnalysisTargetIdentity actualTarget =
            target ?? Target();
        return
        new(
            GrantId,
            actualTarget,
            SourceGeneration(actualTarget.SpaceId));
    }

    private static AnalysisGrantValidationRequest
        GrantValidationRequest(
            AnalysisTargetIdentity target,
            AnalysisLocator locator,
            AnalysisCapability capability,
            DateTimeOffset? evaluatedAtUtc = null) =>
        new(
            GrantId,
            target,
            locator,
            capability,
            evaluatedAtUtc ?? ObservedAt);

    private static AnalysisAuthorizedJobRequest AuthorizedRequest(
        AnalysisJobRequest request,
        AnalysisTargetIdentity target,
        AnalysisCapability capability,
        AnalysisGrantSourceGeneration generation) =>
        new(
            request,
            GrantValidationRequest(
                target,
                request.Intent.Locator,
                capability),
            generation);

    private static string ChangedFingerprint(string value) =>
        AnalysisCanonicalJson.ComputeSha256(
            "changed:" + value);

    private static AnalysisTargetIdentity Target(
        Guid? spaceId = null,
        Guid? assetId = null,
        string sourceSha = SourceSha,
        long metadataVersion = 2,
        long? pageOrderVersion = 3,
        long lifecycleVersion = 1) =>
        AnalysisTargetIdentity.Create(
            spaceId ?? SpaceId,
            assetId ?? AssetId,
            sourceSha,
            metadataVersion,
            pageOrderVersion,
            lifecycleVersion);

    private static AnalysisProcessorIdentity Processor(
        AnalysisCapability capability,
        AnalysisInputDependency dependencies,
        string processorKey = "processor",
        string processorVersion = "1",
        string? modelKey = null,
        string? modelVersion = null) =>
        AnalysisProcessorIdentity.Create(
            processorKey,
            processorVersion,
            capability,
            dependencies,
            modelKey,
            modelVersion);

    private static AnalysisIntentIdentity Intent(
        AnalysisTargetIdentity target,
        AnalysisProcessorIdentity processor,
        AnalysisLocator? locator = null,
        string parameterFingerprint = ParametersSha) =>
        AnalysisIntentIdentity.Create(
            target,
            processor,
            locator ?? AnalysisWholeAssetLocator.Instance,
            parameterFingerprint);

    private static AnalysisIntentIdentity ContentOnlyOcrIntent() =>
        Intent(
            Target(),
            Processor(
                AnalysisCapability.Ocr,
                AnalysisInputDependency.ContentSha256));

    private static string Fingerprint(
        AnalysisIntentIdentity intent) =>
        AnalysisIntentCanonicalIdentity.ComputeFingerprint(
            intent);

    private static void AssertInvalidJob(Action action)
    {
        AnalysisContractException error =
            Assert.Throws<AnalysisContractException>(action);
        Assert.Equal(
            AnalysisContractCode.InvalidJob,
            error.Code);
    }

    private static void AssertInvalidGrant(Action action)
    {
        AnalysisContractException error =
            Assert.Throws<AnalysisContractException>(action);
        Assert.Equal(
            AnalysisContractCode.InvalidGrant,
            error.Code);
    }

    private static void AssertInvalidTransition(Action action)
    {
        AnalysisContractException error =
            Assert.Throws<AnalysisContractException>(action);
        Assert.Equal(
            AnalysisContractCode.InvalidTransition,
            error.Code);
    }

    private static void AssertInvalidArtifact(Action action)
    {
        AnalysisContractException error =
            Assert.Throws<AnalysisContractException>(action);
        Assert.Equal(
            AnalysisContractCode.InvalidArtifact,
            error.Code);
    }

    private static void AssertInvalidManual(Action action)
    {
        AnalysisContractException error =
            Assert.Throws<AnalysisContractException>(action);
        Assert.Equal(
            AnalysisContractCode.InvalidManualRevision,
            error.Code);
    }

    private static async Task AssertInvalidCodeAsync(
        string expectedCode,
        Func<Task> action)
    {
        AnalysisContractException error =
            await Assert.ThrowsAsync<AnalysisContractException>(
                action);
        Assert.Equal(expectedCode, error.Code);
    }
}
