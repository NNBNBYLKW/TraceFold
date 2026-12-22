using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Domain.Analysis;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Persistence.Analysis;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Analysis;

/// <summary>
/// Source-only persistence regressions. The synthetic space gate, temporary
/// SQLite database and mutable clock in this file are test doubles. They are not
/// a real owned gate, product-host success, or human confirmation. These tests
/// were authored as NotCompiled/NotRun and do not execute product code here.
/// </summary>
public sealed class AnalysisConsentBoundGrantPersistenceTests
{
    private static readonly DateTimeOffset ScopeStartsAtUtc =
        new(2026, 11, 8, 10, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ConsentAtUtc =
        ScopeStartsAtUtc.AddMinutes(5);

    private static readonly DateTimeOffset GrantIssuedAtUtc =
        ScopeStartsAtUtc.AddMinutes(6);

    private static readonly DateTimeOffset GrantCreatedAtUtc =
        ScopeStartsAtUtc.AddMinutes(7);

    private static readonly DateTimeOffset EvaluationAtUtc =
        ScopeStartsAtUtc.AddMinutes(10);

    private static readonly DateTimeOffset GrantExpiresAtUtc =
        ScopeStartsAtUtc.AddMinutes(50);

    private static readonly DateTimeOffset ScopeExpiresAtUtc =
        ScopeStartsAtUtc.AddHours(1);

    [Fact]
    public async Task Missing_approval_revision_and_receipt_failures_insert_no_grant()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ConsentPersistenceEnvironment environment =
            await ConsentPersistenceEnvironment.CreateAsync(token);
        Guid assetId = await environment.Database.SeedFormalAssetAsync(
            "consent-source.png",
            displayName: "Consent source",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        ApprovedSource approved = await environment.ConfirmAsync(
            "approved-source",
            assetId,
            metadataVersion: 3,
            token);
        environment.Clock.Set(EvaluationAtUtc);
        AnalysisTargetIdentity target =
            await environment.ReadTargetAsync(assetId, token);
        var store = new EfAnalysisGrantPersistenceStore(
            environment.SpaceId,
            environment.CreateGate(),
            new SyntheticWriteGate(environment.Generation),
            environment.Clock);

        AnalysisConsentSourceKey missingSource = Source(
            environment.SpaceId,
            "missing-source");
        AnalysisGrantCreateResult missingApproval =
            await store.CreateAsync(
                CreateRequest(
                    missingSource,
                    target,
                    environment.Generation,
                    authorizationRevision: 0),
                token);
        Assert.Equal(
            AnalysisGrantCreateStatus.Unauthorized,
            missingApproval.Status);

        AnalysisGrantCreateResult wrongRevision =
            await store.CreateAsync(
                CreateRequest(
                    approved.Source,
                    target,
                    environment.Generation,
                    authorizationRevision: 0),
                token);
        Assert.Equal(
            AnalysisGrantCreateStatus.Conflict,
            wrongRevision.Status);

        var wrongGeneration = new AnalysisGrantSourceGeneration(
            environment.SpaceId.Value,
            environment.Generation.SourceRevision,
            environment.Generation.RestoreGeneration + 1,
            environment.Generation.RevocationGeneration);
        AnalysisGrantCreateResult changedGeneration =
            await store.CreateAsync(
                CreateRequest(
                    approved.Source,
                    target,
                    wrongGeneration),
                token);
        Assert.Equal(
            AnalysisGrantCreateStatus.SourceChanged,
            changedGeneration.Status);

        Assert.Equal(
            1,
            await environment.DeleteOperationAsync(
                approved.Receipt.OperationId,
                token));
        AnalysisGrantCreateResult missingReceipt =
            await store.CreateAsync(
                CreateRequest(
                    approved.Source,
                    target,
                    environment.Generation),
                token);
        Assert.Equal(
            AnalysisGrantCreateStatus.Unknown,
            missingReceipt.Status);
        Assert.Equal(0, await environment.CountGrantsAsync(token));
    }

    [Fact]
    public async Task Withdrawing_source_A_leaves_source_B_and_global_generation_usable()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ConsentPersistenceEnvironment environment =
            await ConsentPersistenceEnvironment.CreateAsync(token);
        Guid assetA = await environment.Database.SeedFormalAssetAsync(
            "source-a.png",
            displayName: "Source A",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        Guid assetB = await environment.Database.SeedFormalAssetAsync(
            "source-b.png",
            displayName: "Source B",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        ApprovedSource approvedA = await environment.ConfirmAsync(
            "source-a",
            assetA,
            metadataVersion: 3,
            token);
        ApprovedSource approvedB = await environment.ConfirmAsync(
            "source-b",
            assetB,
            metadataVersion: 3,
            token);
        AnalysisGrantSourceGeneration generationBefore =
            await environment.ReadGenerationAsync(token);

        environment.Clock.Set(EvaluationAtUtc.AddMinutes(1));
        await environment.WithdrawAsync(approvedA, token);
        AnalysisGrantSourceGeneration generationAfter =
            await environment.ReadGenerationAsync(token);

        Assert.Equal(generationBefore, generationAfter);
        Assert.Equal(
            AnalysisConsentHeadState.Revoked,
            (await environment.ReadHeadAsync(approvedA.Source, token))!.State);
        Assert.Equal(
            AnalysisConsentHeadState.Active,
            (await environment.ReadHeadAsync(approvedB.Source, token))!.State);

        AnalysisTargetIdentity targetA =
            await environment.ReadTargetAsync(assetA, token);
        AnalysisTargetIdentity targetB =
            await environment.ReadTargetAsync(assetB, token);
        var store = new EfAnalysisGrantPersistenceStore(
            environment.SpaceId,
            environment.CreateGate(),
            new SyntheticWriteGate(environment.Generation),
            environment.Clock);

        AnalysisGrantCreateResult revokedA =
            await store.CreateAsync(
                CreateRequest(
                    approvedA.Source,
                    targetA,
                    environment.Generation),
                token);
        Assert.Equal(
            AnalysisGrantCreateStatus.Unauthorized,
            revokedA.Status);

        AnalysisGrantCreateResult activeB =
            await store.CreateAsync(
                CreateRequest(
                    approvedB.Source,
                    targetB,
                    environment.Generation),
                token);
        Assert.Equal(
            AnalysisGrantCreateStatus.Created,
            activeB.Status);
        Assert.NotNull(activeB.Record);
        Assert.Equal(1, await environment.CountGrantsAsync(token));
    }

    [Fact]
    public async Task Grant_id_replay_after_withdrawal_returns_only_the_historical_create_ack()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ConsentPersistenceEnvironment environment =
            await ConsentPersistenceEnvironment.CreateAsync(token);
        Guid assetId = await environment.Database.SeedFormalAssetAsync(
            "historical-replay.png",
            displayName: "Historical replay",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        ApprovedSource approved = await environment.ConfirmAsync(
            "historical-source",
            assetId,
            metadataVersion: 3,
            token);
        environment.Clock.Set(EvaluationAtUtc);
        AnalysisTargetIdentity target =
            await environment.ReadTargetAsync(assetId, token);
        var store = new EfAnalysisGrantPersistenceStore(
            environment.SpaceId,
            environment.CreateGate(),
            new SyntheticWriteGate(environment.Generation),
            environment.Clock);
        AnalysisGrantCreateRequest createRequest = CreateRequest(
            approved.Source,
            target,
            environment.Generation);

        AnalysisGrantCreateResult created =
            await store.CreateAsync(createRequest, token);
        Assert.Equal(AnalysisGrantCreateStatus.Created, created.Status);
        Assert.NotNull(created.Record);

        environment.Clock.Set(EvaluationAtUtc.AddMinutes(1));
        await environment.WithdrawAsync(approved, token);
        AnalysisConsentSourceHead revokedHead =
            (await environment.ReadHeadAsync(approved.Source, token))!;
        Assert.Equal(AnalysisConsentHeadState.Revoked, revokedHead.State);
        Assert.Equal(2, revokedHead.AuthorizationRevision);

        environment.Clock.Set(EvaluationAtUtc.AddMinutes(2));
        var replayRequest = new AnalysisGrantCreateRequest(
            createRequest.Grant,
            createRequest.ExpectedSourceGeneration,
            GrantCreatedAtUtc.AddMinutes(2));
        AnalysisGrantCreateResult replay =
            await store.CreateAsync(replayRequest, token);
        Assert.Equal(
            AnalysisGrantCreateStatus.Idempotent,
            replay.Status);
        Assert.NotNull(replay.Record);
        Assert.Equal(
            created.Record.CreatedAtUtc,
            replay.Record.CreatedAtUtc);
        Assert.Equal(
            created.Record.SourceGeneration,
            replay.Record.SourceGeneration);
        Assert.Equal(
            AnalysisGrantReplayRules.ComputeCanonicalGrantFingerprint(
                created.Record.Grant),
            AnalysisGrantReplayRules.ComputeCanonicalGrantFingerprint(
                replay.Record.Grant));
        Assert.Equal(
            created.Record.Grant.Capabilities,
            replay.Record.Grant.Capabilities);
        Assert.Null(created.Record.RevokedAtUtc);
        Assert.Null(created.Record.RevocationId);
        Assert.Null(replay.Record.RevokedAtUtc);
        Assert.Null(replay.Record.RevocationId);
        Assert.Equal(1, await environment.CountGrantsAsync(token));

        AnalysisConsentSourceHead unchangedHead =
            (await environment.ReadHeadAsync(approved.Source, token))!;
        Assert.Equal(AnalysisConsentHeadState.Revoked, unchangedHead.State);
        Assert.Equal(2, unchangedHead.AuthorizationRevision);

        var validator = new EfAnalysisGrantValidator(
            environment.SpaceId,
            environment.CreateGate(),
            environment.Clock);
        AnalysisGrantValidationResult validation =
            await validator.ValidateAsync(
                new AnalysisGrantValidationRequest(
                    createRequest.Grant.GrantId,
                    target,
                    AnalysisWholeAssetLocator.Instance,
                    AnalysisCapability.MetadataRuleCandidates,
                    EvaluationAtUtc.AddMinutes(2)),
                token);
        Assert.Equal(
            AnalysisGrantValidationStatus.Revoked,
            validation.Status);
        Assert.Null(validation.ValidatedGrant);
    }

    [Fact]
    public async Task Persisted_comic_page_order_cannot_be_hidden_by_a_null_caller_target()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ConsentPersistenceEnvironment environment =
            await ConsentPersistenceEnvironment.CreateAsync(token);
        Guid assetId = await environment.Database.SeedFormalAssetAsync(
            "becomes-comic.cbz",
            displayName: "Becomes comic",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        ApprovedSource approved = await environment.ConfirmAsync(
            "comic-source",
            assetId,
            metadataVersion: 3,
            token);
        await AddComicOrderGraphAsync(
            environment.Database,
            assetId,
            token);
        environment.Clock.Set(EvaluationAtUtc);

        AnalysisTargetIdentity observed =
            await environment.ReadTargetAsync(assetId, token);
        Assert.NotNull(observed.PageOrderVersion);
        AnalysisTargetIdentity callerTarget =
            AnalysisTargetIdentity.Create(
                observed.SpaceId,
                observed.AssetId,
                observed.SourceSha256,
                observed.MetadataVersion,
                pageOrderVersion: null,
                observed.LifecycleVersion);
        Assert.Null(callerTarget.PageOrderVersion);

        var store = new EfAnalysisGrantPersistenceStore(
            environment.SpaceId,
            environment.CreateGate(),
            new SyntheticWriteGate(environment.Generation),
            environment.Clock);
        AnalysisGrantCreateResult result =
            await store.CreateAsync(
                CreateRequest(
                    approved.Source,
                    callerTarget,
                    environment.Generation),
                token);

        Assert.Equal(
            AnalysisGrantCreateStatus.Unauthorized,
            result.Status);
        Assert.Equal(
            AnalysisConsentSourceCode.ConsumerUnsupported,
            result.ReasonCode);
        Assert.Equal(0, await environment.CountGrantsAsync(token));
    }

    [Fact]
    public async Task Elapsed_expiry_or_clock_regression_after_reads_fails_closed_before_insert()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ConsentPersistenceEnvironment environment =
            await ConsentPersistenceEnvironment.CreateAsync(token);
        Guid assetId = await environment.Database.SeedFormalAssetAsync(
            "clock-source.png",
            displayName: "Clock source",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        ApprovedSource approved = await environment.ConfirmAsync(
            "clock-source",
            assetId,
            metadataVersion: 3,
            token);
        AnalysisTargetIdentity target =
            await environment.ReadTargetAsync(assetId, token);
        var store = new EfAnalysisGrantPersistenceStore(
            environment.SpaceId,
            environment.CreateGate(),
            new SyntheticWriteGate(environment.Generation),
            environment.Clock);

        environment.Clock.UseNextReads(
            EvaluationAtUtc,
            ScopeExpiresAtUtc);
        AnalysisGrantCreateResult crossedExpiry =
            await store.CreateAsync(
                CreateRequest(
                    approved.Source,
                    target,
                    environment.Generation),
                token);
        Assert.Equal(
            AnalysisGrantCreateStatus.Unauthorized,
            crossedExpiry.Status);
        Assert.Equal(
            AnalysisConsentSourceCode.TimeInactive,
            crossedExpiry.ReasonCode);

        environment.Clock.UseNextReads(
            EvaluationAtUtc,
            EvaluationAtUtc.AddMinutes(-1));
        AnalysisGrantCreateResult clockRegression =
            await store.CreateAsync(
                CreateRequest(
                    approved.Source,
                    target,
                    environment.Generation),
                token);
        Assert.Equal(
            AnalysisGrantCreateStatus.Unknown,
            clockRegression.Status);
        Assert.Equal(
            "analysis.grant.create_clock_regression",
            clockRegression.ReasonCode);
        Assert.Equal(0, await environment.CountGrantsAsync(token));
    }

    [Fact]
    public async Task Validator_rejects_a_persisted_extra_capability_outside_the_approved_scope()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ConsentPersistenceEnvironment environment =
            await ConsentPersistenceEnvironment.CreateAsync(token);
        Guid assetId = await environment.Database.SeedFormalAssetAsync(
            "extra-capability.png",
            displayName: "Extra capability",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        ApprovedSource approved = await environment.ConfirmAsync(
            "extra-capability-source",
            assetId,
            metadataVersion: 3,
            token);
        environment.Clock.Set(EvaluationAtUtc);
        AnalysisTargetIdentity target =
            await environment.ReadTargetAsync(assetId, token);
        AnalysisGrant singleCapabilityGrant = CreateGrant(
            approved.Source,
            target,
            environment.Generation,
            authorizationRevision: 1);
        AnalysisGrant multiCapabilityGrant = CreateGrant(
            approved.Source,
            target,
            environment.Generation,
            authorizationRevision: 1,
            capabilities:
            [
                AnalysisCapability.MetadataRuleCandidates,
                AnalysisCapability.Ocr
            ]);

        await SeedGrantAsync(
            environment,
            singleCapabilityGrant,
            token);
        AnalysisGrantPersistenceRecord persisted =
            await SeedGrantAsync(
                environment,
                multiCapabilityGrant,
                token);
        Assert.Equal(
            new[]
            {
                AnalysisCapability.MetadataRuleCandidates,
                AnalysisCapability.Ocr
            },
            persisted.Grant.Capabilities);

        var validator = new EfAnalysisGrantValidator(
            environment.SpaceId,
            environment.CreateGate(),
            environment.Clock);
        AnalysisGrantValidationResult singleCapabilityResult =
            await validator.ValidateAsync(
                new AnalysisGrantValidationRequest(
                    singleCapabilityGrant.GrantId,
                    target,
                    AnalysisWholeAssetLocator.Instance,
                    AnalysisCapability.MetadataRuleCandidates,
                    EvaluationAtUtc),
                token);
        Assert.Equal(
            AnalysisGrantValidationStatus.Valid,
            singleCapabilityResult.Status);
        Assert.True(singleCapabilityResult.IsValid);
        Assert.NotNull(singleCapabilityResult.ValidatedGrant);

        AnalysisGrantValidationResult multiCapabilityResult =
            await validator.ValidateAsync(
                new AnalysisGrantValidationRequest(
                    multiCapabilityGrant.GrantId,
                    target,
                    AnalysisWholeAssetLocator.Instance,
                    AnalysisCapability.MetadataRuleCandidates,
                    EvaluationAtUtc),
                token);
        Assert.Equal(
            AnalysisGrantValidationStatus.ScopeMismatch,
            multiCapabilityResult.Status);
        Assert.Equal(
            AnalysisConsentSourceCode.ScopeUnsupported,
            multiCapabilityResult.ReasonCode);
        Assert.False(multiCapabilityResult.IsValid);
        Assert.Null(multiCapabilityResult.ValidatedGrant);
    }

    [Fact]
    public async Task Validator_cleanup_that_crosses_expiry_cannot_return_valid()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ConsentPersistenceEnvironment environment =
            await ConsentPersistenceEnvironment.CreateAsync(token);
        Guid assetId = await environment.Database.SeedFormalAssetAsync(
            "cleanup-expiry.png",
            displayName: "Cleanup expiry",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        ApprovedSource approved = await environment.ConfirmAsync(
            "cleanup-source",
            assetId,
            metadataVersion: 3,
            token);
        environment.Clock.Set(EvaluationAtUtc);
        AnalysisTargetIdentity target =
            await environment.ReadTargetAsync(assetId, token);
        AnalysisGrant grant = CreateGrant(
            approved.Source,
            target,
            environment.Generation,
            authorizationRevision: 1);
        await SeedGrantAsync(environment, grant, token);

        var baselineValidator = new EfAnalysisGrantValidator(
            environment.SpaceId,
            environment.CreateGate(),
            environment.Clock);
        AnalysisGrantValidationResult baseline =
            await baselineValidator.ValidateAsync(
                new AnalysisGrantValidationRequest(
                    grant.GrantId,
                    target,
                    AnalysisWholeAssetLocator.Instance,
                    AnalysisCapability.MetadataRuleCandidates,
                    EvaluationAtUtc),
                token);
        Assert.Equal(
            AnalysisGrantValidationStatus.Valid,
            baseline.Status);
        Assert.True(baseline.IsValid);
        Assert.NotNull(baseline.ValidatedGrant);

        int expiryHookCalls = 0;
        var expiryValidator = new EfAnalysisGrantValidator(
            environment.SpaceId,
            environment.CreateGate(
                afterContextDispose: () =>
                {
                    expiryHookCalls++;
                    environment.Clock.Set(ScopeExpiresAtUtc);
                }),
            environment.Clock);
        AnalysisGrantValidationResult expired =
            await expiryValidator.ValidateAsync(
                new AnalysisGrantValidationRequest(
                    grant.GrantId,
                    target,
                    AnalysisWholeAssetLocator.Instance,
                    AnalysisCapability.MetadataRuleCandidates,
                    EvaluationAtUtc),
                token);

        Assert.Equal(1, expiryHookCalls);
        Assert.Equal(AnalysisGrantValidationStatus.Expired, expired.Status);
        Assert.False(expired.IsValid);
        Assert.Null(expired.ValidatedGrant);
    }

    [Fact]
    public async Task Public_request_default_decline_and_undefined_decision_do_not_commit()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ConsentPersistenceEnvironment environment =
            await ConsentPersistenceEnvironment.CreateAsync(token);
        Guid assetId = await environment.Database.SeedFormalAssetAsync(
            "decision-boundary.png",
            displayName: "Decision boundary",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        var selections = new[]
        {
            new LibrarySelectionEntry(assetId, 3, 0)
        };
        (
            AnalysisConsentReviewDecision Decision,
            AnalysisConsentCommandStatus Status,
            string ReasonCode)[]
            cases =
            [
                (
                    default(AnalysisConsentReviewDecision),
                    AnalysisConsentCommandStatus.Unknown,
                    "analysis.consent.command.review_invalid"),
                (
                    AnalysisConsentReviewDecision.Decline,
                    AnalysisConsentCommandStatus.Declined,
                    "analysis.consent.command.review_declined"),
                (
                    (AnalysisConsentReviewDecision)99,
                    AnalysisConsentCommandStatus.Unknown,
                    "analysis.consent.command.review_invalid")
            ];

        foreach ((
            AnalysisConsentReviewDecision decision,
            AnalysisConsentCommandStatus expectedStatus,
            string expectedReason) in cases)
        {
            var receiver = new FixedTrustedDiagnosticReceiver();
            IAnalysisConsentCommandService service =
                new EfAnalysisConsentCommandService(
                    environment.SpaceId,
                    environment.CreateGate(),
                    new SyntheticReviewDialog(
                        (_, _) => ValueTask.FromResult(decision)),
                    diagnosticReceiver: receiver,
                    timeProvider: environment.Clock);
            AnalysisConsentCommandResult result =
                await service.RequestConfirmationAsync(
                    selections,
                    ScopeTimePolicy(),
                    token);

            Assert.Equal(expectedStatus, result.Status);
            Assert.Equal(expectedReason, result.ReasonCode);
            Assert.NotNull(result.OperationId);
            Assert.Null(result.Receipt);
            Assert.Equal(
                0,
                await environment.CountConsentHeadRowsAsync(token));
            Assert.Equal(
                0,
                await environment.CountConsentOperationRowsAsync(token));
        }
    }

    [Fact]
    public async Task Public_request_releases_preview_boundaries_then_reacquires_after_accept()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ConsentPersistenceEnvironment environment =
            await ConsentPersistenceEnvironment.CreateAsync(token);
        Guid assetId = await environment.Database.SeedFormalAssetAsync(
            "accepted-review.png",
            displayName: "Accepted review",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        var selections = new[]
        {
            new LibrarySelectionEntry(assetId, 3, 0)
        };
        var trace = new BoundaryTrace();
        string[] previewClosed =
        [
            "space-acquired-1",
            "context-opened-1",
            "transaction-released-1",
            "context-disposed-1",
            "space-disposed-1"
        ];
        string[] completed =
        [
            .. previewClosed,
            "review-called",
            "space-acquired-2",
            "context-opened-2",
            "transaction-released-2",
            "context-disposed-2",
            "space-disposed-2"
        ];
        var dialog = new SyntheticReviewDialog(
            async (review, cancellationToken) =>
            {
                Assert.Equal(previewClosed, trace.Snapshot());
                Assert.Equal(assetId, Assert.Single(review.Targets).AssetId);
                Assert.Equal(
                    0,
                    await environment.CountConsentHeadRowsAsync(
                        cancellationToken));
                Assert.Equal(
                    0,
                    await environment.CountConsentOperationRowsAsync(
                        cancellationToken));
                trace.Add("review-called");
                return AnalysisConsentReviewDecision.Accept;
            });
        var receiver = new FixedTrustedDiagnosticReceiver();
        IAnalysisConsentCommandService service =
            new EfAnalysisConsentCommandService(
                environment.SpaceId,
                environment.CreateGate(trace: trace),
                dialog,
                diagnosticReceiver: receiver,
                timeProvider: environment.Clock);

        AnalysisConsentCommandResult result =
            await service.RequestConfirmationAsync(
                selections,
                ScopeTimePolicy(),
                token);

        Assert.Equal(AnalysisConsentCommandStatus.Committed, result.Status);
        Assert.NotNull(result.Receipt);
        Assert.Equal(completed, trace.Snapshot());
        Assert.Equal(
            1,
            await environment.CountConsentHeadRowsAsync(token));
        Assert.Equal(
            1,
            await environment.CountConsentOperationRowsAsync(token));
    }

    [Fact]
    public async Task Public_request_rejects_dialog_time_bound_changes_without_operation_write()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await RunDialogMutationScenarioAsync(
            DialogMutation.Target,
            token);
        await RunDialogMutationScenarioAsync(
            DialogMutation.Generation,
            token);
        await RunDialogMutationScenarioAsync(
            DialogMutation.Head,
            token);
        await RunDialogMutationScenarioAsync(
            DialogMutation.Time,
            token);
        await RunDialogMutationScenarioAsync(
            DialogMutation.DatabaseIdentity,
            token);
    }

    [Fact]
    public async Task Public_request_snapshots_callers_once_and_rejects_selection_exception()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ConsentPersistenceEnvironment environment =
            await ConsentPersistenceEnvironment.CreateAsync(token);
        Guid assetId = await environment.Database.SeedFormalAssetAsync(
            "selection-snapshot.png",
            displayName: "Selection snapshot",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        var selection =
            new LibrarySelectionEntry(assetId, 3, 0);
        var countingSelections = new CountingSelectionList(selection);
        var snapshottedReceiver = new FixedTrustedDiagnosticReceiver();
        IAnalysisConsentCommandService snapshottedService =
            new EfAnalysisConsentCommandService(
                environment.SpaceId,
                environment.CreateGate(),
                new SyntheticReviewDialog(
                    (_, _) => ValueTask.FromResult(
                        AnalysisConsentReviewDecision.Accept)),
                diagnosticReceiver: snapshottedReceiver,
                timeProvider: environment.Clock);

        AnalysisConsentCommandResult committed =
            await snapshottedService.RequestConfirmationAsync(
                countingSelections,
                ScopeTimePolicy(),
                token);

        Assert.Equal(AnalysisConsentCommandStatus.Committed, committed.Status);
        Assert.Equal(1, countingSelections.Enumerations);
        int headsBeforeException =
            await environment.CountConsentHeadRowsAsync(token);
        int operationsBeforeException =
            await environment.CountConsentOperationRowsAsync(token);

        var throwingReceiver = new FixedTrustedDiagnosticReceiver();
        IAnalysisConsentCommandService throwingService =
            new EfAnalysisConsentCommandService(
                environment.SpaceId,
                environment.CreateGate(),
                new SyntheticReviewDialog(
                    (_, _) => throw new InvalidOperationException(
                        "dialogs must not open for an invalid selection")),
                diagnosticReceiver: throwingReceiver,
                timeProvider: environment.Clock);
        AnalysisConsentCommandResult rejected =
            await throwingService.RequestConfirmationAsync(
                new ThrowingSelectionList(selection),
                ScopeTimePolicy(),
                token);

        Assert.Equal(AnalysisConsentCommandStatus.Rejected, rejected.Status);
        Assert.Null(rejected.OperationId);
        Assert.Equal(
            "analysis.consent.command.invalid_selection",
            rejected.ReasonCode);
        Assert.Equal(
            headsBeforeException,
            await environment.CountConsentHeadRowsAsync(token));
        Assert.Equal(
            operationsBeforeException,
            await environment.CountConsentOperationRowsAsync(token));
    }

    [Fact]
    public async Task Public_request_corrupt_generation_fails_closed_after_ordered_cleanup()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using ConsentPersistenceEnvironment environment =
            await ConsentPersistenceEnvironment.CreateAsync(token);
        Guid assetId = await environment.Database.SeedFormalAssetAsync(
            "diagnostic-source.png",
            displayName: "Diagnostic source",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        await environment.CorruptGenerationRecordHashAsync(token);
        var contextCleanupFailure =
            new InvalidOperationException("controlled context cleanup");
        var spaceCleanupFailure =
            new InvalidOperationException("controlled space cleanup");
        var receiver = new FixedTrustedDiagnosticReceiver();
        var trace = new BoundaryTrace();
        var dialog = new SyntheticReviewDialog(
            (_, _) => throw new InvalidOperationException(
                "dialog must not open after decode failure"));
        IAnalysisConsentCommandService service =
            new EfAnalysisConsentCommandService(
                environment.SpaceId,
                environment.CreateGate(
                    trace: trace,
                    afterContextDispose: () => throw contextCleanupFailure,
                    afterSpaceDispose: () => throw spaceCleanupFailure),
                dialog,
                diagnosticReceiver: receiver,
                timeProvider: environment.Clock);

        AnalysisConsentCommandResult result =
            await service.RequestConfirmationAsync(
                [
                    new LibrarySelectionEntry(
                        assetId,
                        3,
                        0)
                ],
                ScopeTimePolicy(),
                token);

        Assert.Equal(AnalysisConsentCommandStatus.Unknown, result.Status);
        Assert.Equal(0, dialog.CallCount);
        Assert.Equal(
            [
                "space-acquired-1",
                "context-opened-1",
                "transaction-released-1",
                "context-disposed-1",
                "space-disposed-1"
            ],
            trace.Snapshot());
        Assert.Equal(1, receiver.ReceiveCalls);
        AnalysisConsentCommandDiagnosticReport report =
            Assert.IsType<AnalysisConsentCommandDiagnosticReport>(
                receiver.Report);
        Assert.Equal(result.OperationId, report.OperationId);
        Assert.Equal(result.Status, report.Status);
        Assert.Equal(result.ReasonCode, report.ReasonCode);
        Assert.Equal(
            "analysis.consent.persistence.generation_unknown",
            result.ReasonCode);
        Assert.Equal(
            "analysis.consent.persistence.generation_unknown",
            report.Diagnostic.PrimaryCode);
        AnalysisPersistenceRowException decodeCause =
            Assert.IsType<AnalysisPersistenceRowException>(
                report.Diagnostic.PrimaryCause);
        Assert.Contains(
            "source-generation hash",
            decodeCause.Message);
        Assert.Collection(
            report.Diagnostic.CleanupFailures,
            first =>
            {
                Assert.Equal(
                    AnalysisConsentSourceCleanupStage.ContextUse,
                    first.Stage);
                Assert.Same(contextCleanupFailure, first.Cause);
            },
            second =>
            {
                Assert.Equal(
                    AnalysisConsentSourceCleanupStage.SpaceUse,
                    second.Stage);
                Assert.Same(spaceCleanupFailure, second.Cause);
            });
        Assert.Equal(
            0,
            await environment.CountConsentHeadRowsAsync(token));
        Assert.Equal(
            0,
            await environment.CountConsentOperationRowsAsync(token));
    }

    private static AnalysisConsentSourceKey Source(
        SpaceId spaceId,
        string sourceId) =>
        AnalysisConsentSourceKey.Create(
            spaceId.Value,
            AnalysisGrantSourceKind.ExplicitAssetSelection,
            sourceId);

    private static AnalysisConsentTimePolicy ScopeTimePolicy() =>
        new(ScopeStartsAtUtc, ScopeExpiresAtUtc);

    private static AnalysisGrantCreateRequest CreateRequest(
        AnalysisConsentSourceKey source,
        AnalysisTargetIdentity target,
        AnalysisGrantSourceGeneration expectedGeneration,
        long authorizationRevision = 1,
        IReadOnlyList<AnalysisCapability>? capabilities = null) =>
        new(
            CreateGrant(
                source,
                target,
                expectedGeneration,
                authorizationRevision,
                capabilities),
            expectedGeneration,
            GrantCreatedAtUtc);

    private static AnalysisGrant CreateGrant(
        AnalysisConsentSourceKey source,
        AnalysisTargetIdentity target,
        AnalysisGrantSourceGeneration generation,
        long authorizationRevision,
        IReadOnlyList<AnalysisCapability>? capabilities = null) =>
        AnalysisGrant.Create(
            Guid.NewGuid(),
            target,
            AnalysisWholeAssetLocator.Instance,
            capabilities ?? [AnalysisCapability.MetadataRuleCandidates],
            new AnalysisGrantSource(
                source.Kind,
                source.SourceId,
                generation.SourceRevision),
            authorizationRevision,
            GrantIssuedAtUtc,
            GrantExpiresAtUtc,
            generation.RevocationGeneration);

    private static async Task<AnalysisGrantPersistenceRecord> SeedGrantAsync(
        ConsentPersistenceEnvironment environment,
        AnalysisGrant grant,
        CancellationToken cancellationToken)
    {
        var requested = new AnalysisGrantPersistenceRecord(
            grant,
            environment.Generation,
            GrantCreatedAtUtc,
            revokedAtUtc: null,
            revocationId: null);
        AnalysisGrantPersistenceRow row =
            AnalysisGrantPersistenceRowCodec.Encode(requested);
        AnalysisGrantPersistenceRecord decoded =
            AnalysisGrantPersistenceRowCodec.Decode(row);
        await using MediaDesktopDbContext context =
            await environment.Database
                .CreateContextFactory()
                .CreateDbContextAsync(cancellationToken);
        context.Set<AnalysisGrantPersistenceRow>().Add(row);
        Assert.Equal(
            1,
            await context.SaveChangesAsync(cancellationToken));
        return decoded;
    }

    private static async Task AddComicOrderGraphAsync(
        TestMediaDatabase database,
        Guid assetId,
        CancellationToken cancellationToken)
    {
        const long sourceLength = 1;
        string sourceSha256 =
            assetId.ToString("N").PadRight(64, 'A');
        Guid sourceVersionId = Guid.NewGuid();
        Guid snapshotId = Guid.NewGuid();
        DateTimeOffset now =
            DateTimeOffset.Parse("2026-11-08T10:06:00Z");
        await using MediaDesktopDbContext context =
            await database
                .CreateContextFactory()
                .CreateDbContextAsync(cancellationToken);
        await using var transaction =
            await context.Database.BeginTransactionAsync(
                cancellationToken);

        int mediaUpdated =
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE media_assets
                SET media_kind = {"comic"}
                WHERE id = {assetId}
                """, cancellationToken);
        Assert.Equal(1, mediaUpdated);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO comic_volumes
                (asset_id, active_source_version_id, volume_state,
                 created_at_utc, updated_at_utc)
            VALUES
                ({assetId}, {(Guid?)null}, {"active"}, {now}, {now})
            """, cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO comic_source_versions
                (id, comic_asset_id, source_sha256, source_length,
                 manifest_version, order_version, history_version,
                 current_order_snapshot_id, created_at_utc, retired_at_utc,
                 source_kind)
            VALUES
                ({sourceVersionId}, {assetId}, {sourceSha256},
                 {sourceLength}, {1}, {1}, {0}, {(Guid?)null}, {now},
                 {(DateTimeOffset?)null}, {"CbzArchive"})
            """, cancellationToken);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO comic_order_snapshots
                (id, source_version_id, sequence, display_page_ids_json,
                 order_kind, created_at_utc, superseded_at_utc)
            VALUES
                ({snapshotId}, {sourceVersionId}, {0}, {"[]"},
                 {"natural"}, {now}, {(DateTimeOffset?)null})
            """, cancellationToken);
        int sourceUpdated =
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE comic_source_versions
                SET current_order_snapshot_id = {snapshotId}
                WHERE id = {sourceVersionId}
                """, cancellationToken);
        Assert.Equal(1, sourceUpdated);
        int volumeUpdated =
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE comic_volumes
                SET active_source_version_id = {sourceVersionId}
                WHERE asset_id = {assetId}
                """, cancellationToken);
        Assert.Equal(1, volumeUpdated);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task RunDialogMutationScenarioAsync(
        DialogMutation mutation,
        CancellationToken cancellationToken)
    {
        await using ConsentPersistenceEnvironment environment =
            await ConsentPersistenceEnvironment.CreateAsync(
                cancellationToken);
        Guid assetId = await environment.Database.SeedFormalAssetAsync(
            $"dialog-{mutation}.png",
            displayName: $"Dialog {mutation}",
            metadataVersion: 3,
            mediaKind: MediaKind.Image);
        var selection =
            new LibrarySelectionEntry(assetId, 3, 0);
        var trace = new BoundaryTrace();
        string[] previewClosed =
        [
            "space-acquired-1",
            "context-opened-1",
            "transaction-released-1",
            "context-disposed-1",
            "space-disposed-1"
        ];
        Func<int, RootIdentity>? databaseIdentity =
            mutation == DialogMutation.DatabaseIdentity
                ? acquisition => acquisition == 1
                    ? environment.SpaceContext.DataRoot.Identity
                    : new RootIdentity(2, new string('3', 32))
                : null;
        var dialog = new SyntheticReviewDialog(
            async (review, token) =>
            {
                Assert.Equal(previewClosed, trace.Snapshot());
                await MutateAfterReviewAsync(
                    environment,
                    mutation,
                    review,
                    token);
                return AnalysisConsentReviewDecision.Accept;
            });
        var receiver = new FixedTrustedDiagnosticReceiver();
        IAnalysisConsentCommandService service =
            new EfAnalysisConsentCommandService(
                environment.SpaceId,
                environment.CreateGate(
                    trace: trace,
                    databaseIdentity: databaseIdentity),
                dialog,
                diagnosticReceiver: receiver,
                timeProvider: environment.Clock);

        AnalysisConsentCommandResult result =
            await service.RequestConfirmationAsync(
                [selection],
                ScopeTimePolicy(),
                cancellationToken);

        (
            AnalysisConsentCommandStatus ExpectedStatus,
            string ExpectedReason) expected = mutation switch
            {
                DialogMutation.Target => (
                    AnalysisConsentCommandStatus.Rejected,
                    AnalysisConsentSourceCode.StaleSelection),
                DialogMutation.Generation => (
                    AnalysisConsentCommandStatus.Rejected,
                    AnalysisConsentSourceCode.StaleGeneration),
                DialogMutation.Head => (
                    AnalysisConsentCommandStatus.Rejected,
                    AnalysisConsentSourceCode.RevisionConflict),
                DialogMutation.Time => (
                    AnalysisConsentCommandStatus.Rejected,
                    AnalysisConsentSourceCode.TimeInactive),
                DialogMutation.DatabaseIdentity => (
                    AnalysisConsentCommandStatus.Unknown,
                    "analysis.consent.persistence.space_changed"),
                _ => throw new ArgumentOutOfRangeException(nameof(mutation))
            };
        Assert.Equal(1, dialog.CallCount);
        Assert.Equal(expected.ExpectedStatus, result.Status);
        Assert.Equal(expected.ExpectedReason, result.ReasonCode);
        Assert.Equal(
            0,
            await environment.CountConsentOperationRowsAsync(
                cancellationToken));
        Assert.Equal(
            mutation == DialogMutation.Head ? 1 : 0,
            await environment.CountConsentHeadRowsAsync(cancellationToken));
    }

    private static async Task MutateAfterReviewAsync(
        ConsentPersistenceEnvironment environment,
        DialogMutation mutation,
        AnalysisConsentReview review,
        CancellationToken cancellationToken)
    {
        switch (mutation)
        {
            case DialogMutation.Target:
                await environment.AdvanceTargetMetadataVersionAsync(
                    Assert.Single(review.Targets).AssetId,
                    cancellationToken);
                break;
            case DialogMutation.Generation:
                await environment.AdvanceGenerationAsync(cancellationToken);
                break;
            case DialogMutation.Head:
                await environment.SeedReviewedHeadAsync(
                    review,
                    cancellationToken);
                break;
            case DialogMutation.Time:
                environment.Clock.Set(review.TimePolicy.ExpiresAtUtc);
                break;
            case DialogMutation.DatabaseIdentity:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mutation));
        }
    }

    private sealed class ConsentPersistenceEnvironment : IAsyncDisposable
    {
        private ConsentPersistenceEnvironment(
            TestMediaDatabase database,
            SpaceId spaceId,
            SpaceContext spaceContext,
            AnalysisGrantSourceGeneration generation,
            MutableTestClock clock)
        {
            Database = database;
            SpaceId = spaceId;
            SpaceContext = spaceContext;
            Generation = generation;
            Clock = clock;
        }

        internal TestMediaDatabase Database { get; }

        internal SpaceId SpaceId { get; }

        internal SpaceContext SpaceContext { get; }

        internal AnalysisGrantSourceGeneration Generation { get; }

        internal MutableTestClock Clock { get; }

        internal static async Task<ConsentPersistenceEnvironment>
            CreateAsync(CancellationToken cancellationToken)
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
                    new SpaceDescriptor(spaceId, "Synthetic consent space"),
                    dataRoot,
                    new string('A', 64));
                var generation = new AnalysisGrantSourceGeneration(
                    spaceId.Value,
                    sourceRevision: 7,
                    restoreGeneration: 1,
                    revocationGeneration: 0);
                var clock = new MutableTestClock(ConsentAtUtc);
                await using MediaDesktopDbContext context =
                    await database
                        .CreateContextFactory()
                        .CreateDbContextAsync(cancellationToken);
                context
                    .Set<AnalysisSourceGenerationPersistenceRow>()
                    .Add(
                        AnalysisGrantPersistenceRowCodec.EncodeGeneration(
                            generation,
                            ConsentAtUtc));
                Assert.Equal(
                    1,
                    await context.SaveChangesAsync(cancellationToken));
                return new(
                    database,
                    spaceId,
                    spaceContext,
                    generation,
                    clock);
            }
            catch
            {
                await database.DisposeAsync();
                throw;
            }
        }

        internal IAnalysisGrantPersistenceSpaceGate CreateGate(
            Action? afterContextDispose = null,
            Action? afterSpaceDispose = null,
            BoundaryTrace? trace = null,
            Func<int, RootIdentity>? databaseIdentity = null) =>
            new SyntheticSpaceGate(
                acquisition => new SyntheticSpaceUse(
                    SpaceContext,
                    Database.CreateContextFactory(),
                    afterContextDispose,
                    afterSpaceDispose,
                    trace,
                    acquisition,
                    databaseIdentity?.Invoke(acquisition)
                        ?? SpaceContext.DataRoot.Identity),
                trace);

        internal async Task<ApprovedSource> ConfirmAsync(
            string sourceId,
            Guid assetId,
            long metadataVersion,
            CancellationToken cancellationToken)
        {
            AnalysisConsentSourceKey source = Source(SpaceId, sourceId);
            Guid operationId = Guid.NewGuid();
            var request = new AnalysisConsentConfirmationRequest(
                operationId,
                source,
                expectedAuthorizationRevision: 0,
                Generation,
                [
                    new AnalysisConsentSelectionExpectation(
                        assetId,
                        metadataVersion,
                        AnalysisWholeAssetLocator.Instance)
                ],
                [AnalysisCapability.MetadataRuleCandidates],
                ScopeTimePolicy());
            var coordinator = new EfAnalysisConsentSourceCoordinator(
                SpaceId,
                CreateGate(),
                Clock);
            AnalysisConsentSourceCommitResult result =
                await coordinator.ConfirmAsync(request, cancellationToken);
            Assert.Equal(
                AnalysisConsentSourceCommitStatus.Committed,
                result.Status);
            AnalysisConsentOperationReceipt receipt =
                Assert.IsType<AnalysisConsentOperationReceipt>(
                    result.Receipt);
            Assert.Equal(operationId, receipt.OperationId);
            return new(source, receipt);
        }

        internal async Task WithdrawAsync(
            ApprovedSource approved,
            CancellationToken cancellationToken)
        {
            var request = new AnalysisConsentWithdrawalRequest(
                Guid.NewGuid(),
                approved.Source,
                approved.Receipt.ResultAuthorizationRevision,
                Guid.NewGuid(),
                approved.Receipt.GroupFingerprint,
                approved.Receipt.GroupSchemaVersion);
            var coordinator = new EfAnalysisConsentSourceCoordinator(
                SpaceId,
                CreateGate(),
                Clock);
            AnalysisConsentSourceCommitResult result =
                await coordinator.WithdrawAsync(
                    request,
                    cancellationToken);
            Assert.Equal(
                AnalysisConsentSourceCommitStatus.Committed,
                result.Status);
        }

        internal async Task<AnalysisTargetIdentity> ReadTargetAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Database
                    .CreateContextFactory()
                    .CreateDbContextAsync(cancellationToken);
            AnalysisCurrentTargetsReadResult result =
                await AnalysisGrantCurrentTargetReader.ReadAsync(
                    context,
                    SpaceId.Value,
                    [assetId],
                    cancellationToken);
            Assert.True(result.IsReliable);
            return Assert.Single(result.Targets);
        }

        internal async Task<AnalysisConsentSourceHead?> ReadHeadAsync(
            AnalysisConsentSourceKey source,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Database
                    .CreateContextFactory()
                    .CreateDbContextAsync(cancellationToken);
            AnalysisConsentSourceHeadPersistenceRow? row =
                await context
                    .Set<AnalysisConsentSourceHeadPersistenceRow>()
                    .AsNoTracking()
                    .SingleOrDefaultAsync(
                        value => value.SpaceId == source.SpaceId
                            && value.SourceKind
                                == source.Kind
                                    .ToString()
                                    .ToLowerInvariant()
                            && value.SourceId == source.SourceId,
                        cancellationToken);
            return row is null
                ? null
                : AnalysisConsentSourcePersistenceRowCodec.DecodeHead(row);
        }

        internal async Task<int> DeleteOperationAsync(
            Guid operationId,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Database
                    .CreateContextFactory()
                    .CreateDbContextAsync(cancellationToken);
            return await context
                .Set<AnalysisConsentSourceOperationPersistenceRow>()
                .Where(row => row.OperationId == operationId)
                .ExecuteDeleteAsync(cancellationToken);
        }

        internal async Task<int> CountConsentHeadRowsAsync(
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Database
                    .CreateContextFactory()
                    .CreateDbContextAsync(cancellationToken);
            return await context
                .Set<AnalysisConsentSourceHeadPersistenceRow>()
                .CountAsync(cancellationToken);
        }

        internal async Task<int> CountConsentOperationRowsAsync(
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Database
                    .CreateContextFactory()
                    .CreateDbContextAsync(cancellationToken);
            return await context
                .Set<AnalysisConsentSourceOperationPersistenceRow>()
                .CountAsync(cancellationToken);
        }

        internal async Task CorruptGenerationRecordHashAsync(
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Database
                    .CreateContextFactory()
                    .CreateDbContextAsync(cancellationToken);
            AnalysisSourceGenerationPersistenceRow row =
                await context
                    .Set<AnalysisSourceGenerationPersistenceRow>()
                    .SingleAsync(
                        value => value.SpaceId == SpaceId.Value,
                        cancellationToken);
            row.RecordSha256 = new string('F', 64);
            Assert.Equal(
                1,
                await context.SaveChangesAsync(cancellationToken));
        }

        internal async Task AdvanceTargetMetadataVersionAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Database
                    .CreateContextFactory()
                    .CreateDbContextAsync(cancellationToken);
            Assert.Equal(
                1,
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE media_assets
                    SET metadata_version = metadata_version + 1
                    WHERE id = {assetId}
                    """, cancellationToken));
        }

        internal async Task AdvanceGenerationAsync(
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Database
                    .CreateContextFactory()
                    .CreateDbContextAsync(cancellationToken);
            AnalysisSourceGenerationPersistenceRow row =
                await context
                    .Set<AnalysisSourceGenerationPersistenceRow>()
                    .SingleAsync(
                        value => value.SpaceId == SpaceId.Value,
                        cancellationToken);
            AnalysisGrantSourceGeneration current =
                AnalysisGrantPersistenceRowCodec
                    .DecodeGeneration(row)
                    .Generation;
            var next = new AnalysisGrantSourceGeneration(
                current.SpaceId,
                current.SourceRevision + 1,
                current.RestoreGeneration,
                current.RevocationGeneration);
            AnalysisSourceGenerationPersistenceRow encoded =
                AnalysisGrantPersistenceRowCodec.EncodeGeneration(
                    next,
                    EvaluationAtUtc);
            row.SourceRevision = encoded.SourceRevision;
            row.RestoreGeneration = encoded.RestoreGeneration;
            row.RevocationGeneration = encoded.RevocationGeneration;
            row.UpdatedAtUtc = encoded.UpdatedAtUtc;
            row.RecordSha256 = encoded.RecordSha256;
            Assert.Equal(
                1,
                await context.SaveChangesAsync(cancellationToken));
        }

        internal async Task SeedReviewedHeadAsync(
            AnalysisConsentReview review,
            CancellationToken cancellationToken)
        {
            AnalysisConsentScope scope = AnalysisConsentScope.Create(
                review.Source,
                review.Targets.Select(target =>
                    new AnalysisConsentScopeEntry(
                        target.AssetId,
                        target.Locator)),
                [AnalysisCapability.MetadataRuleCandidates],
                review.TimePolicy);
            AnalysisConsentSourceHead head =
                AnalysisConsentSourceHead.Active(
                    scope,
                    1,
                    Guid.NewGuid(),
                    review.ExpectedGeneration,
                    review.ObservedAtUtc.AddMinutes(1));
            await using MediaDesktopDbContext context =
                await Database
                    .CreateContextFactory()
                    .CreateDbContextAsync(cancellationToken);
            context
                .Set<AnalysisConsentSourceHeadPersistenceRow>()
                .Add(AnalysisConsentSourcePersistenceRowCodec.EncodeHead(
                    head));
            Assert.Equal(
                1,
                await context.SaveChangesAsync(cancellationToken));
        }

        internal async Task<int> CountGrantsAsync(
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Database
                    .CreateContextFactory()
                    .CreateDbContextAsync(cancellationToken);
            return await context
                .Set<AnalysisGrantPersistenceRow>()
                .CountAsync(cancellationToken);
        }

        internal async Task<AnalysisGrantSourceGeneration>
            ReadGenerationAsync(CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Database
                    .CreateContextFactory()
                    .CreateDbContextAsync(cancellationToken);
            AnalysisSourceGenerationPersistenceRow row =
                await context
                    .Set<AnalysisSourceGenerationPersistenceRow>()
                    .AsNoTracking()
                    .SingleAsync(
                        value => value.SpaceId == SpaceId.Value,
                        cancellationToken);
            return AnalysisGrantPersistenceRowCodec
                .DecodeGeneration(row)
                .Generation;
        }

        public ValueTask DisposeAsync() => Database.DisposeAsync();
    }

    private sealed class BoundaryTrace
    {
        private readonly object _sync = new();
        private readonly List<string> _events = [];

        internal void Add(string value)
        {
            lock (_sync)
            {
                _events.Add(value);
            }
        }

        internal string[] Snapshot()
        {
            lock (_sync)
            {
                return _events.ToArray();
            }
        }
    }

    private sealed class SyntheticReviewDialog(
        Func<
            AnalysisConsentReview,
            CancellationToken,
            ValueTask<AnalysisConsentReviewDecision>> review)
        : IAnalysisConsentReviewDialog
    {
        private int _callCount;

        internal int CallCount => Volatile.Read(ref _callCount);

        public ValueTask<AnalysisConsentReviewDecision> ReviewAsync(
            AnalysisConsentReview candidate,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _callCount);
            return review(candidate, cancellationToken);
        }
    }

    private sealed class CountingSelectionList(
        LibrarySelectionEntry selection)
        : IReadOnlyList<LibrarySelectionEntry>
    {
        private int _enumerations;

        internal int Enumerations => Volatile.Read(ref _enumerations);

        public LibrarySelectionEntry this[int index] =>
            index == 0
                ? selection
                : throw new ArgumentOutOfRangeException(nameof(index));

        public int Count => 1;

        public IEnumerator<LibrarySelectionEntry> GetEnumerator()
        {
            Interlocked.Increment(ref _enumerations);
            yield return selection;
        }

        System.Collections.IEnumerator
            System.Collections.IEnumerable.GetEnumerator() =>
            GetEnumerator();
    }

    private sealed class ThrowingSelectionList(
        LibrarySelectionEntry selection)
        : IReadOnlyList<LibrarySelectionEntry>
    {
        public LibrarySelectionEntry this[int index] =>
            index == 0
                ? selection
                : throw new ArgumentOutOfRangeException(nameof(index));

        public int Count => 1;

        public IEnumerator<LibrarySelectionEntry> GetEnumerator() =>
            throw new InvalidOperationException(
                "caller selection enumeration failed");

        System.Collections.IEnumerator
            System.Collections.IEnumerable.GetEnumerator() =>
            GetEnumerator();
    }

    private sealed class FixedTrustedDiagnosticReceiver
        : IAnalysisConsentCommandDiagnosticReceiver
    {
        private int _receiveCalls;

        internal int ReceiveCalls => Volatile.Read(ref _receiveCalls);

        internal AnalysisConsentCommandDiagnosticReport? Report
        {
            get;
            private set;
        }

        public ValueTask ReceiveAsync(
            AnalysisConsentCommandDiagnosticReport report)
        {
            Interlocked.Increment(ref _receiveCalls);
            Report = report;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SyntheticSpaceGate(
        Func<int, IAnalysisGrantPersistenceSpaceUse> createUse,
        BoundaryTrace? trace)
        : IAnalysisGrantPersistenceSpaceGate
    {
        private int _acquisitions;

        public ValueTask<
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceSpaceUse>> AcquireAsync(
            SpaceId expectedSpaceId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int acquisition =
                Interlocked.Increment(ref _acquisitions);
            trace?.Add($"space-acquired-{acquisition}");
            IAnalysisGrantPersistenceSpaceUse use =
                createUse(acquisition);
            if (use.Context.SpaceId != expectedSpaceId)
            {
                return ValueTask.FromResult(
                    AnalysisGrantPersistenceGateResult<
                        IAnalysisGrantPersistenceSpaceUse>.Unauthorized(
                        "test.synthetic_space_mismatch"));
            }
            return ValueTask.FromResult(
                AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceSpaceUse>.Verified(use));
        }
    }

    private sealed class SyntheticSpaceUse(
        SpaceContext context,
        IDbContextFactory<MediaDesktopDbContext> contexts,
        Action? afterContextDispose,
        Action? afterSpaceDispose,
        BoundaryTrace? trace,
        int acquisition,
        RootIdentity databaseIdentity)
        : IAnalysisGrantPersistenceSpaceUse
    {
        private int _opened;
        private readonly SyntheticRootClaimLease _lease =
            new(context);

        public SpaceContext Context { get; } = context;

        public RootIdentity DatabaseIdentity { get; } =
            databaseIdentity;

        public IRootClaimLease ManagedLease => _lease;

        public async ValueTask<IAnalysisGrantPersistenceContextUse>
            OpenContextAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _opened, 1) != 0)
            {
                throw new InvalidOperationException(
                    "test.synthetic_space_single_context");
            }
            trace?.Add($"context-opened-{acquisition}");
            MediaDesktopDbContext databaseContext = await contexts
                .CreateDbContextAsync(cancellationToken);
            return new SyntheticContextUse(
                databaseContext,
                afterContextDispose,
                trace,
                acquisition);
        }

        public async ValueTask DisposeAsync()
        {
            await _lease.DisposeAsync();
            trace?.Add($"space-disposed-{acquisition}");
            afterSpaceDispose?.Invoke();
        }
    }

    private sealed class SyntheticContextUse(
        MediaDesktopDbContext context,
        Action? afterContextDispose,
        BoundaryTrace? trace,
        int acquisition)
        : IAnalysisGrantPersistenceContextUse
    {
        public MediaDesktopDbContext Context { get; } = context;

        public async ValueTask DisposeAsync()
        {
            trace?.Add(
                Context.Database.CurrentTransaction is null
                    ? $"transaction-released-{acquisition}"
                    : $"transaction-live-{acquisition}");
            await Context.DisposeAsync();
            trace?.Add($"context-disposed-{acquisition}");
            afterContextDispose?.Invoke();
        }
    }

    private sealed class SyntheticRootClaimLease
        : IRootClaimLease
    {
        private int _disposed;

        public SyntheticRootClaimLease(SpaceContext context)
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

        internal bool IsDisposed =>
            Volatile.Read(ref _disposed) != 0;

        public void Dispose()
        {
            Interlocked.Exchange(ref _disposed, 1);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SyntheticWriteGate(
        AnalysisGrantSourceGeneration generation)
        : IAnalysisGrantPersistenceWriteGate
    {
        public ValueTask<
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceCreateAuthorization>>
            AuthorizeCreateAsync(
                SpaceId expectedSpaceId,
                IAnalysisGrantPersistenceSpaceUse spaceUse,
                AnalysisGrantCreateRequest request,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (expectedSpaceId.Value != generation.SpaceId
                || spaceUse.Context.SpaceId != expectedSpaceId)
            {
                return ValueTask.FromResult(
                    AnalysisGrantPersistenceGateResult<
                        IAnalysisGrantPersistenceCreateAuthorization>
                        .Unauthorized("test.synthetic_write_mismatch"));
            }
            return ValueTask.FromResult(
                AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceCreateAuthorization>
                    .Verified(new SyntheticCreateAuthorization(request)));
        }

        public ValueTask<
            AnalysisGrantPersistenceGateResult<
                IAnalysisGrantPersistenceRevokeAuthorization>>
            AuthorizeRevokeAsync(
                SpaceId expectedSpaceId,
                IAnalysisGrantPersistenceSpaceUse spaceUse,
                AnalysisGrantRevokeRequest request,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (expectedSpaceId.Value != generation.SpaceId
                || spaceUse.Context.SpaceId != expectedSpaceId)
            {
                return ValueTask.FromResult(
                    AnalysisGrantPersistenceGateResult<
                        IAnalysisGrantPersistenceRevokeAuthorization>
                        .Unauthorized("test.synthetic_write_mismatch"));
            }
            var expected = new AnalysisGrantSourceGeneration(
                generation.SpaceId,
                generation.SourceRevision,
                generation.RestoreGeneration,
                request.ExpectedRevocationGeneration);
            return ValueTask.FromResult(
                AnalysisGrantPersistenceGateResult<
                    IAnalysisGrantPersistenceRevokeAuthorization>
                    .Verified(
                        new SyntheticRevokeAuthorization(
                            request,
                            expected)));
        }
    }

    private sealed class SyntheticCreateAuthorization(
        AnalysisGrantCreateRequest request)
        : IAnalysisGrantPersistenceCreateAuthorization
    {
        public AnalysisGrantCreateRequest BoundRequest { get; } = request;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SyntheticRevokeAuthorization(
        AnalysisGrantRevokeRequest request,
        AnalysisGrantSourceGeneration expectedGeneration)
        : IAnalysisGrantPersistenceRevokeAuthorization
    {
        public AnalysisGrantRevokeRequest BoundRequest { get; } = request;

        public AnalysisGrantSourceGeneration ExpectedGeneration
        {
            get;
        } = expectedGeneration;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class MutableTestClock(
        DateTimeOffset utcNow)
        : TimeProvider
    {
        private readonly object _sync = new();
        private DateTimeOffset _utcNow = utcNow;
        private readonly Queue<DateTimeOffset> _nextReads = [];

        public override DateTimeOffset GetUtcNow()
        {
            lock (_sync)
            {
                return _nextReads.Count == 0
                    ? _utcNow
                    : _nextReads.Dequeue();
            }
        }

        internal void Set(DateTimeOffset utcNow)
        {
            lock (_sync)
            {
                _utcNow = utcNow;
                _nextReads.Clear();
            }
        }

        internal void UseNextReads(params DateTimeOffset[] values)
        {
            lock (_sync)
            {
                _nextReads.Clear();
                foreach (DateTimeOffset value in values)
                {
                    _nextReads.Enqueue(value);
                }
            }
        }
    }

    private sealed record ApprovedSource(
        AnalysisConsentSourceKey Source,
        AnalysisConsentOperationReceipt Receipt);

    private enum DialogMutation
    {
        Target,
        Generation,
        Head,
        Time,
        DatabaseIdentity
    }
}
