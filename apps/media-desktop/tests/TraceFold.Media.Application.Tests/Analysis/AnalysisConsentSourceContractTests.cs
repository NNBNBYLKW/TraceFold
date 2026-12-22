using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;
using Xunit;

namespace TraceFold.Media.Application.Tests.Analysis;

/// <summary>
/// Pure value tests for grouped analysis consent sources. No database, file,
/// process, host or product UI path is opened.
/// </summary>
public sealed class AnalysisConsentSourceContractTests
{
    private static readonly Guid SpaceId =
        Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid AssetA =
        Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly Guid AssetB =
        Guid.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly Guid OtherAsset =
        Guid.Parse("20000000-0000-0000-0000-000000000003");
    private static readonly Guid ConfirmOperationId =
        Guid.Parse("30000000-0000-0000-0000-000000000001");
    private static readonly Guid LaterConfirmOperationId =
        Guid.Parse("30000000-0000-0000-0000-000000000002");
    private static readonly Guid RevokeOperationId =
        Guid.Parse("30000000-0000-0000-0000-000000000003");
    private static readonly Guid RevocationId =
        Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset ObservedAtUtc =
        new(2026, 11, 8, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LaterUtc =
        ObservedAtUtc.AddMinutes(10);
    private static readonly string SourceSha =
        new('A', 64);
    private static readonly string OtherSha =
        new('B', 64);

    [Fact]
    public void Group_scope_copies_inputs_and_keeps_multiple_sources_per_space()
    {
        var selections = new[]
        {
            Selection(AssetB),
            Selection(AssetA)
        };
        var capabilities = new[]
        {
            AnalysisCapability.MetadataRuleCandidates
        };
        AnalysisConsentSourceKey source = Source("group-a");
        AnalysisConsentTimePolicy policy = Policy();
        AnalysisGrantSourceGeneration generation = Generation();
        var request = new AnalysisConsentConfirmationRequest(
            ConfirmOperationId,
            source,
            expectedAuthorizationRevision: 0,
            generation,
            selections,
            capabilities,
            policy);

        selections[0] = Selection(OtherAsset);
        capabilities[0] = AnalysisCapability.Ocr;

        Assert.Equal(
            [AssetA, AssetB],
            request.Selections.Select(selection => selection.AssetId));
        Assert.Equal(
            [AnalysisCapability.MetadataRuleCandidates],
            request.Capabilities);

        AnalysisConsentConfirmationDecision first = Confirm(
            request,
            [Target(AssetA), Target(AssetB)],
            ObservedAtUtc);
        AnalysisConsentConfirmationDecision second = Confirm(
            new AnalysisConsentConfirmationRequest(
                LaterConfirmOperationId,
                Source("group-b"),
                expectedAuthorizationRevision: 0,
                generation,
                [Selection(AssetA)],
                [AnalysisCapability.MetadataRuleCandidates],
                policy),
            [Target(AssetA)],
            ObservedAtUtc);

        Assert.Equal(
            AnalysisConsentConfirmationStatus.Apply,
            first.Status);
        Assert.Equal(
            AnalysisConsentConfirmationStatus.Apply,
            second.Status);
        Assert.NotNull(first.ProposedHead);
        Assert.NotNull(second.ProposedHead);
        Assert.Equal(2, first.ProposedHead.ApprovedScope!.Entries.Count);
        Assert.Equal(SpaceId, first.ProposedHead.Source.SpaceId);
        Assert.Equal(SpaceId, second.ProposedHead.Source.SpaceId);
        Assert.NotEqual(
            first.ProposedHead.Source.SourceId,
            second.ProposedHead.Source.SourceId);
    }

    [Fact]
    public void Active_head_and_receipt_bind_group_identity_and_current_target()
    {
        ApprovedSource approved = Approve(
            assetIds: [AssetA, AssetB]);
        AnalysisConsentSourceHead head = approved.Head;
        AnalysisConsentOperationReceipt receipt = approved.Receipt;

        Assert.Equal(AnalysisConsentHeadState.Active, head.State);
        Assert.Equal(1, head.AuthorizationRevision);
        Assert.Equal(head.ChangedAtUtc, receipt.RecordedAtUtc);
        Assert.Equal(head.Generation, receipt.Generation);
        Assert.Equal(head.AuthorizationRevision,
            receipt.ResultAuthorizationRevision);
        Assert.Equal(head.AuthorizationRevision - 1,
            receipt.PriorAuthorizationRevision);
        Assert.Equal(head.ApprovalOperationId, receipt.OperationId);
        Assert.Equal(
            head.ApprovalGroupFingerprint,
            receipt.GroupFingerprint);
        Assert.Equal(
            head.ApprovalGroupSchemaVersion,
            receipt.GroupSchemaVersion);

        AnalysisTargetIdentity changedMetadataTarget =
            Target(AssetA, metadataVersion: 9);
        AnalysisConsentGrantBindingResult eligible = BindGrant(
            approved,
            changedMetadataTarget,
            AnalysisWholeAssetLocator.Instance,
            AnalysisCapability.MetadataRuleCandidates,
            LaterUtc);
        Assert.Equal(
            AnalysisConsentGrantBindingStatus.Eligible,
            eligible.Status);
        Assert.NotNull(eligible.Binding);
        Assert.Equal(9, eligible.Binding.CurrentTarget.MetadataVersion);
        Assert.Equal(
            head.ApprovalGroupFingerprint,
            eligible.Binding.ApprovalGroupFingerprint);

        AnalysisGrantSourceGeneration changedGeneration =
            Generation(sourceRevision: 8);
        AnalysisConsentGrantBindingResult staleTuple =
            AnalysisConsentSourceRules.BindGrant(
                approved.Request.Source,
                AnalysisConsentSourceHeadReadResult.Found(head),
                AnalysisConsentOperationReadResult.Found(receipt),
                changedGeneration,
                changedMetadataTarget,
                AnalysisWholeAssetLocator.Instance,
                AnalysisCapability.MetadataRuleCandidates,
                LaterUtc);
        Assert.Equal(
            AnalysisConsentGrantBindingStatus.ApprovalGenerationMismatch,
            staleTuple.Status);

        AnalysisConsentGrantBindingResult outsideGroup =
            BindGrant(
                approved,
                Target(OtherAsset),
                AnalysisWholeAssetLocator.Instance,
                AnalysisCapability.MetadataRuleCandidates,
                LaterUtc);
        Assert.Equal(
            AnalysisConsentGrantBindingStatus.ScopeMismatch,
            outsideGroup.Status);

        AnalysisConsentOperationReceipt mismatchedRecordTime =
            AnalysisConsentOperationReceipt.Confirmed(
                approved.Request.OperationId,
                approved.Receipt.EffectFingerprint,
                approved.Receipt.PriorAuthorizationRevision,
                approved.Head.ApprovedScope!,
                approved.Generation,
                approved.Head.ChangedAtUtc.AddSeconds(1));
        AnalysisConsentGrantBindingResult timeMismatch =
            AnalysisConsentSourceRules.BindGrant(
                approved.Request.Source,
                AnalysisConsentSourceHeadReadResult.Found(approved.Head),
                AnalysisConsentOperationReadResult.Found(
                    mismatchedRecordTime),
                approved.Generation,
                changedMetadataTarget,
                AnalysisWholeAssetLocator.Instance,
                AnalysisCapability.MetadataRuleCandidates,
                LaterUtc);
        Assert.Equal(
            AnalysisConsentGrantBindingStatus.Unknown,
            timeMismatch.Status);
        Assert.Equal(
            AnalysisConsentSourceCode.ApprovalReceiptMismatch,
            timeMismatch.ReasonCode);
    }

    [Fact]
    public void Restore_and_revocation_generation_changes_each_fail_closed()
    {
        ApprovedSource approved = Approve(assetIds: [AssetA]);
        AnalysisGrantSourceGeneration restoreChanged =
            Generation(restoreGeneration: 2);
        AnalysisGrantSourceGeneration revocationChanged =
            Generation(revocationGeneration: 1);

        AnalysisConsentGrantBindingResult restoreResult =
            BindGrantWithGeneration(
                approved,
                restoreChanged,
                Target(AssetA));
        AnalysisConsentGrantBindingResult revocationResult =
            BindGrantWithGeneration(
                approved,
                revocationChanged,
                Target(AssetA));

        Assert.Equal(
            AnalysisConsentGrantBindingStatus.ApprovalGenerationMismatch,
            restoreResult.Status);
        Assert.Equal(
            AnalysisConsentGrantBindingStatus.ApprovalGenerationMismatch,
            revocationResult.Status);
    }

    [Fact]
    public void Explicit_reconfirmation_after_revoke_uses_new_tuple_without_reviving_old_head()
    {
        ApprovedSource original = Approve(
            assetIds: [AssetA],
            operationId: ConfirmOperationId);
        AnalysisConsentWithdrawalDecision revokedDecision =
            AnalysisConsentSourceRules.Withdraw(
                Revocation(original),
                AnalysisConsentOperationReadResult.KnownAbsent(),
                AnalysisConsentSourceHeadReadResult.Found(original.Head),
                LaterUtc);
        Assert.Equal(
            AnalysisConsentWithdrawalStatus.Apply,
            revokedDecision.Status);
        AnalysisConsentSourceHead revokedHead =
            revokedDecision.ProposedHead
            ?? throw new InvalidOperationException();
        AnalysisConsentOperationReceipt revokedReceipt =
            revokedDecision.ProposedReceipt
            ?? throw new InvalidOperationException();
        Assert.Equal(2, revokedHead.AuthorizationRevision);

        AnalysisGrantSourceGeneration changedGeneration =
            Generation(
                sourceRevision: 8,
                restoreGeneration: 2,
                revocationGeneration: 1);
        AnalysisConsentGrantBindingResult staleOldHead =
            AnalysisConsentSourceRules.BindGrant(
                original.Request.Source,
                AnalysisConsentSourceHeadReadResult.Found(original.Head),
                AnalysisConsentOperationReadResult.Found(
                    original.Receipt),
                changedGeneration,
                Target(AssetA),
                AnalysisWholeAssetLocator.Instance,
                AnalysisCapability.MetadataRuleCandidates,
                LaterUtc.AddMinutes(1));
        Assert.Equal(
            AnalysisConsentGrantBindingStatus.ApprovalGenerationMismatch,
            staleOldHead.Status);

        Guid reconfirmOperationId =
            Guid.Parse("30000000-0000-0000-0000-000000000070");
        var confirmation =
            new AnalysisConsentConfirmationRequest(
                reconfirmOperationId,
                original.Request.Source,
                revokedHead.AuthorizationRevision,
                changedGeneration,
                [Selection(AssetA, metadataVersion: 4)],
                [AnalysisCapability.MetadataRuleCandidates],
                Policy());
        AnalysisConsentConfirmationDecision reconfirmed =
            AnalysisConsentSourceRules.Confirm(
                confirmation,
                AnalysisConsentOperationReadResult.KnownAbsent(),
                AnalysisGenerationCurrentReadResult.Found(
                    changedGeneration),
                AnalysisConsentSourceHeadReadResult.Found(revokedHead),
                [Target(AssetA, metadataVersion: 4)],
                LaterUtc.AddMinutes(1));
        Assert.Equal(
            AnalysisConsentConfirmationStatus.Apply,
            reconfirmed.Status);
        AnalysisConsentSourceHead currentHead =
            reconfirmed.ProposedHead
            ?? throw new InvalidOperationException();
        AnalysisConsentOperationReceipt currentReceipt =
            reconfirmed.ProposedReceipt
            ?? throw new InvalidOperationException();
        Assert.Equal(3, currentHead.AuthorizationRevision);
        Assert.Equal(
            changedGeneration,
            currentHead.Generation);
        Assert.Equal(
            revokedHead.AuthorizationRevision + 1,
            currentHead.AuthorizationRevision);
        Assert.Equal(
            AnalysisConsentHeadState.Active,
            currentHead.State);

        AnalysisConsentGrantBindingResult currentBinding =
            AnalysisConsentSourceRules.BindGrant(
                confirmation.Source,
                AnalysisConsentSourceHeadReadResult.Found(currentHead),
                AnalysisConsentOperationReadResult.Found(
                    currentReceipt),
                changedGeneration,
                Target(AssetA, metadataVersion: 4),
                AnalysisWholeAssetLocator.Instance,
                AnalysisCapability.MetadataRuleCandidates,
                LaterUtc.AddMinutes(2));
        Assert.Equal(
            AnalysisConsentGrantBindingStatus.Eligible,
            currentBinding.Status);

        AnalysisConsentConfirmationDecision oldAcknowledgement =
            AnalysisConsentSourceRules.Confirm(
                original.Request,
                AnalysisConsentOperationReadResult.Found(
                    original.Receipt),
                AnalysisGenerationCurrentReadResult.Unknown(
                    "test.current.must_not_be_read"),
                AnalysisConsentSourceHeadReadResult.Unknown(
                    "test.head.must_not_be_read"),
                [],
                default);
        Assert.Equal(
            AnalysisConsentConfirmationStatus.HistoricalReplay,
            oldAcknowledgement.Status);
        Assert.Null(oldAcknowledgement.ProposedHead);
        Assert.Same(
            original.Receipt,
            oldAcknowledgement.HistoricalReceipt);
        Assert.Equal(
            AnalysisConsentHeadState.Revoked,
            revokedHead.State);
    }

    [Fact]
    public void Historical_replay_precedes_current_reads_and_checks_redundant_fields()
    {
        ApprovedSource approved = Approve(assetIds: [AssetA]);
        AnalysisConsentConfirmationDecision replay =
            AnalysisConsentSourceRules.Confirm(
                approved.Request,
                AnalysisConsentOperationReadResult.Found(
                    approved.Receipt),
                AnalysisGenerationCurrentReadResult.Unknown(
                    "test.current.must_not_be_read"),
                AnalysisConsentSourceHeadReadResult.Unknown(
                    "test.head.must_not_be_read"),
                [],
                default);

        Assert.Equal(
            AnalysisConsentConfirmationStatus.HistoricalReplay,
            replay.Status);
        Assert.Same(approved.Receipt, replay.HistoricalReceipt);
        Assert.Null(replay.ProposedHead);
        Assert.Null(replay.ProposedReceipt);

        AnalysisConsentConfirmationDecision unknownHistory =
            AnalysisConsentSourceRules.Confirm(
                approved.Request,
                AnalysisConsentOperationReadResult.Unknown(
                    "test.operation.read_unknown"),
                AnalysisGenerationCurrentReadResult.Unknown(
                    "test.current.must_not_be_read"),
                AnalysisConsentSourceHeadReadResult.Unknown(
                    "test.head.must_not_be_read"),
                [],
                default);
        Assert.Equal(
            AnalysisConsentConfirmationStatus.Unknown,
            unknownHistory.Status);
        Assert.Equal(
            "test.operation.read_unknown",
            unknownHistory.ReasonCode);
        Assert.Null(unknownHistory.ProposedHead);
        Assert.Null(unknownHistory.ProposedReceipt);

        string effectFingerprint =
            AnalysisConsentSourceCanonicalIdentity
                .ComputeConfirmationEffectFingerprint(
                    approved.Request);
        AnalysisConsentOperationReceipt wrongRevision =
            AnalysisConsentOperationReceipt.Confirmed(
                approved.Request.OperationId,
                effectFingerprint,
                approved.Request.ExpectedAuthorizationRevision + 1,
                approved.Head.ApprovedScope!,
                approved.Generation,
                approved.Head.ChangedAtUtc);
        AnalysisConsentConfirmationDecision revisionConflict =
            AnalysisConsentSourceRules.Confirm(
                approved.Request,
                AnalysisConsentOperationReadResult.Found(wrongRevision),
                AnalysisGenerationCurrentReadResult.Unknown(
                    "test.current.must_not_be_read"),
                AnalysisConsentSourceHeadReadResult.Unknown(
                    "test.head.must_not_be_read"),
                [],
                default);
        Assert.Equal(
            AnalysisConsentConfirmationStatus.Conflict,
            revisionConflict.Status);

        AnalysisConsentOperationReceipt wrongGeneration =
            AnalysisConsentOperationReceipt.Confirmed(
                approved.Request.OperationId,
                effectFingerprint,
                approved.Request.ExpectedAuthorizationRevision,
                approved.Head.ApprovedScope!,
                Generation(sourceRevision: 9),
                approved.Head.ChangedAtUtc);
        AnalysisConsentConfirmationDecision generationConflict =
            AnalysisConsentSourceRules.Confirm(
                approved.Request,
                AnalysisConsentOperationReadResult.Found(wrongGeneration),
                AnalysisGenerationCurrentReadResult.Unknown(
                    "test.current.must_not_be_read"),
                AnalysisConsentSourceHeadReadResult.Unknown(
                    "test.head.must_not_be_read"),
                [],
                default);
        Assert.Equal(
            AnalysisConsentConfirmationStatus.Conflict,
            generationConflict.Status);
    }

    [Fact]
    public void Source_revoke_is_local_cas_and_historical_replay_cannot_revive()
    {
        ApprovedSource first = Approve(
            source: Source("group-a"),
            assetIds: [AssetA],
            operationId: ConfirmOperationId);
        ApprovedSource second = Approve(
            source: Source("group-b"),
            assetIds: [AssetB],
            operationId: LaterConfirmOperationId);
        AnalysisConsentWithdrawalRequest revocation =
            Revocation(first);

        AnalysisConsentWithdrawalDecision applied =
            AnalysisConsentSourceRules.Withdraw(
                revocation,
                AnalysisConsentOperationReadResult.KnownAbsent(),
                AnalysisConsentSourceHeadReadResult.Found(first.Head),
                LaterUtc);

        Assert.Equal(AnalysisConsentWithdrawalStatus.Apply, applied.Status);
        Assert.NotNull(applied.ProposedHead);
        Assert.NotNull(applied.ProposedReceipt);
        Assert.Equal(
            AnalysisConsentHeadState.Revoked,
            applied.ProposedHead.State);
        Assert.Equal(2, applied.ProposedHead.AuthorizationRevision);
        Assert.Equal(first.Head.Generation, applied.ProposedHead.Generation);
        Assert.Equal(
            applied.ProposedHead.ChangedAtUtc,
            applied.ProposedReceipt.RecordedAtUtc);
        Assert.Equal(
            first.Head.ApprovalGroupFingerprint,
            applied.ProposedReceipt.GroupFingerprint);
        Assert.Equal(
            first.Head.ApprovalGroupSchemaVersion,
            applied.ProposedReceipt.GroupSchemaVersion);

        Assert.Equal(AnalysisConsentHeadState.Active, second.Head.State);
        AnalysisConsentGrantBindingResult unaffectedSource = BindGrant(
            second,
            Target(AssetB),
            AnalysisWholeAssetLocator.Instance,
            AnalysisCapability.MetadataRuleCandidates,
            LaterUtc);
        Assert.Equal(
            AnalysisConsentGrantBindingStatus.Eligible,
            unaffectedSource.Status);
        Assert.Equal(
            AnalysisConsentSourceCode.GrantNotApproved,
            BindGrant(
                new ApprovedSource(
                    first.Request,
                    first.Generation,
                    applied.ProposedHead,
                    applied.ProposedReceipt,
                    first.Targets),
                Target(AssetA),
                AnalysisWholeAssetLocator.Instance,
                AnalysisCapability.MetadataRuleCandidates,
                LaterUtc).ReasonCode);

        AnalysisConsentWithdrawalDecision replay =
            AnalysisConsentSourceRules.Withdraw(
                revocation,
                AnalysisConsentOperationReadResult.Found(
                    applied.ProposedReceipt),
                AnalysisConsentSourceHeadReadResult.Unknown(
                    "test.head.must_not_be_read"),
                default);
        Assert.Equal(
            AnalysisConsentWithdrawalStatus.HistoricalReplay,
            replay.Status);
        Assert.Same(applied.ProposedReceipt, replay.HistoricalReceipt);

        string effectFingerprint =
            AnalysisConsentSourceCanonicalIdentity
                .ComputeWithdrawalEffectFingerprint(revocation);
        AnalysisConsentOperationReceipt wrongRevocationId =
            AnalysisConsentOperationReceipt.Revoked(
                revocation.OperationId,
                effectFingerprint,
                revocation.ExpectedAuthorizationRevision,
                revocation.Source,
                Guid.Parse("40000000-0000-0000-0000-000000000099"),
                revocation.ExpectedGroupFingerprint,
                revocation.ExpectedGroupSchemaVersion,
                first.Generation,
                LaterUtc);
        AnalysisConsentWithdrawalDecision conflict =
            AnalysisConsentSourceRules.Withdraw(
                revocation,
                AnalysisConsentOperationReadResult.Found(wrongRevocationId),
                AnalysisConsentSourceHeadReadResult.Unknown(
                    "test.head.must_not_be_read"),
                default);
        Assert.Equal(
            AnalysisConsentWithdrawalStatus.Conflict,
            conflict.Status);
    }

    [Fact]
    public void Time_and_consumer_boundaries_fail_closed()
    {
        ApprovedSource approved = Approve(
            assetIds: [AssetA],
            operationId: ConfirmOperationId);
        DateTimeOffset beforeApproval =
            approved.Head.ChangedAtUtc.AddTicks(-1);

        var replacementRequest =
            new AnalysisConsentConfirmationRequest(
                LaterConfirmOperationId,
                approved.Request.Source,
                approved.Head.AuthorizationRevision,
                approved.Generation,
                [Selection(AssetA)],
                [AnalysisCapability.MetadataRuleCandidates],
                approved.Request.TimePolicy);
        AnalysisConsentConfirmationDecision earlyConfirm =
            AnalysisConsentSourceRules.Confirm(
                replacementRequest,
                AnalysisConsentOperationReadResult.KnownAbsent(),
                AnalysisGenerationCurrentReadResult.Found(
                    replacementRequest.ExpectedGeneration),
                AnalysisConsentSourceHeadReadResult.Found(
                    approved.Head),
                [Target(AssetA)],
                beforeApproval);
        Assert.Equal(
            AnalysisConsentConfirmationStatus.Unknown,
            earlyConfirm.Status);
        Assert.Equal(
            AnalysisConsentSourceCode.TimeRegression,
            earlyConfirm.ReasonCode);

        AnalysisConsentWithdrawalDecision earlyRevoke =
            AnalysisConsentSourceRules.Withdraw(
                Revocation(approved),
                AnalysisConsentOperationReadResult.KnownAbsent(),
                AnalysisConsentSourceHeadReadResult.Found(approved.Head),
                beforeApproval);
        Assert.Equal(
            AnalysisConsentWithdrawalStatus.Unknown,
            earlyRevoke.Status);
        Assert.Equal(
            AnalysisConsentSourceCode.TimeRegression,
            earlyRevoke.ReasonCode);

        AnalysisConsentGrantBindingResult earlyGrant = BindGrant(
            approved,
            Target(AssetA),
            AnalysisWholeAssetLocator.Instance,
            AnalysisCapability.MetadataRuleCandidates,
            beforeApproval);
        Assert.Equal(
            AnalysisConsentGrantBindingStatus.TimeInactive,
            earlyGrant.Status);
        Assert.Equal(
            AnalysisConsentSourceCode.TimeRegression,
            earlyGrant.ReasonCode);

        DateTimeOffset expiry =
            approved.Request.TimePolicy.ExpiresAtUtc;
        AnalysisConsentConfirmationDecision expired =
            AnalysisConsentSourceRules.Confirm(
                new AnalysisConsentConfirmationRequest(
                    Guid.Parse(
                        "30000000-0000-0000-0000-000000000071"),
                    approved.Request.Source,
                    approved.Head.AuthorizationRevision,
                    approved.Generation,
                    [Selection(AssetA)],
                    [AnalysisCapability.MetadataRuleCandidates],
                    approved.Request.TimePolicy),
                AnalysisConsentOperationReadResult.KnownAbsent(),
                AnalysisGenerationCurrentReadResult.Found(
                    approved.Generation),
                AnalysisConsentSourceHeadReadResult.Found(
                    approved.Head),
                [Target(AssetA)],
                expiry);
        Assert.Equal(
            AnalysisConsentConfirmationStatus.TimeInactive,
            expired.Status);

        AnalysisConsentConfirmationDecision staleMetadata =
            AnalysisConsentSourceRules.Confirm(
                new AnalysisConsentConfirmationRequest(
                    Guid.Parse(
                        "30000000-0000-0000-0000-000000000072"),
                    approved.Request.Source,
                    approved.Head.AuthorizationRevision,
                    approved.Generation,
                    [Selection(AssetA, metadataVersion: 4)],
                    [AnalysisCapability.MetadataRuleCandidates],
                    approved.Request.TimePolicy),
                AnalysisConsentOperationReadResult.KnownAbsent(),
                AnalysisGenerationCurrentReadResult.Found(
                    approved.Generation),
                AnalysisConsentSourceHeadReadResult.Found(
                    approved.Head),
                [Target(AssetA, metadataVersion: 3)],
                LaterUtc);
        Assert.Equal(
            AnalysisConsentConfirmationStatus.StaleSelection,
            staleMetadata.Status);
        Assert.Equal(
            AnalysisConsentGrantBindingStatus.Eligible,
            BindGrant(
                approved,
                Target(AssetA, metadataVersion: 11),
                AnalysisWholeAssetLocator.Instance,
                AnalysisCapability.MetadataRuleCandidates,
                LaterUtc).Status);

        AnalysisConsentGrantBindingResult pageOrderTarget =
            BindGrant(
                approved,
                Target(AssetA, pageOrderVersion: 3),
                AnalysisWholeAssetLocator.Instance,
                AnalysisCapability.MetadataRuleCandidates,
                LaterUtc);
        Assert.Equal(
            AnalysisConsentGrantBindingStatus.ConsumerUnsupported,
            pageOrderTarget.Status);

        AnalysisConsentConfirmationDecision spacePolicy =
            Confirm(
                new AnalysisConsentConfirmationRequest(
                    LaterConfirmOperationId,
                    Source(
                        "space-policy",
                        AnalysisGrantSourceKind.ExplicitSpacePolicy),
                    expectedAuthorizationRevision: 0,
                    approved.Generation,
                    [Selection(AssetA)],
                    [AnalysisCapability.MetadataRuleCandidates],
                    approved.Request.TimePolicy),
                [Target(AssetA)],
                LaterUtc);
        Assert.Equal(
            AnalysisConsentConfirmationStatus.ScopeUnsupported,
            spacePolicy.Status);

        AnalysisConsentConfirmationDecision otherCapability =
            Confirm(
                new AnalysisConsentConfirmationRequest(
                    LaterConfirmOperationId,
                    approved.Request.Source,
                    expectedAuthorizationRevision: 0,
                    approved.Generation,
                    [Selection(AssetA)],
                    [AnalysisCapability.Ocr],
                    approved.Request.TimePolicy),
                [Target(AssetA)],
                LaterUtc);
        Assert.Equal(
            AnalysisConsentConfirmationStatus.ScopeUnsupported,
            otherCapability.Status);
    }

    [Fact]
    public void Revision_boundary_allows_terminal_revoke_but_not_confirmation_to_max()
    {
        AnalysisConsentSourceKey source = Source("revision-boundary");
        AnalysisGrantSourceGeneration generation = Generation();
        AnalysisConsentScope scope = CreateScope(source, [AssetA]);
        Assert.Equal(
            long.MaxValue,
            AnalysisConsentRevisionLimits.MaximumAuthorizationRevision);
        Assert.Equal(
            long.MaxValue - 1,
            AnalysisConsentRevisionLimits
                .MaximumActiveAuthorizationRevision);
        long maximum = long.MaxValue;
        long activeRevision = long.MaxValue - 1;
        Guid approvalOperationId =
            Guid.Parse("30000000-0000-0000-0000-000000000090");
        AnalysisConsentSourceHead activeHead =
            AnalysisConsentSourceHead.Active(
                scope,
                activeRevision,
                approvalOperationId,
                generation,
                ObservedAtUtc);
        var revocation =
            new AnalysisConsentWithdrawalRequest(
                Guid.Parse("30000000-0000-0000-0000-000000000091"),
                source,
                activeRevision,
                Guid.Parse("40000000-0000-0000-0000-000000000091"),
                activeHead.ApprovalGroupFingerprint
                    ?? throw new InvalidOperationException(),
                activeHead.ApprovalGroupSchemaVersion
                    ?? throw new InvalidOperationException());

        AnalysisConsentWithdrawalDecision revokeAtBoundary =
            AnalysisConsentSourceRules.Withdraw(
                revocation,
                AnalysisConsentOperationReadResult.KnownAbsent(),
                AnalysisConsentSourceHeadReadResult.Found(activeHead),
                LaterUtc);

        Assert.Equal(
            AnalysisConsentWithdrawalStatus.Apply,
            revokeAtBoundary.Status);
        Assert.NotNull(revokeAtBoundary.ProposedHead);
        Assert.Equal(
            AnalysisConsentHeadState.Revoked,
            revokeAtBoundary.ProposedHead.State);
        Assert.Equal(
            maximum,
            revokeAtBoundary.ProposedHead.AuthorizationRevision);
        Assert.Throws<AnalysisContractException>(() =>
            AnalysisConsentSourceHead.Active(
                scope,
                maximum,
                Guid.Parse(
                    "30000000-0000-0000-0000-000000000095"),
                generation,
                ObservedAtUtc));

        var confirmationAtBoundary =
            new AnalysisConsentConfirmationRequest(
                Guid.Parse("30000000-0000-0000-0000-000000000092"),
                source,
                activeRevision,
                generation,
                [Selection(AssetA)],
                [AnalysisCapability.MetadataRuleCandidates],
                Policy());
        AnalysisConsentConfirmationDecision rejectedMaximum =
            AnalysisConsentSourceRules.Confirm(
                confirmationAtBoundary,
                AnalysisConsentOperationReadResult.KnownAbsent(),
                AnalysisGenerationCurrentReadResult.Found(generation),
                AnalysisConsentSourceHeadReadResult.Found(activeHead),
                [Target(AssetA)],
                LaterUtc);
        Assert.Equal(
            AnalysisConsentConfirmationStatus.RevisionConflict,
            rejectedMaximum.Status);

        Assert.Throws<AnalysisContractException>(() =>
            AnalysisConsentOperationReceipt.Confirmed(
                Guid.Parse("30000000-0000-0000-0000-000000000093"),
                new string('C', 64),
                maximum,
                scope,
                generation,
                ObservedAtUtc));

        AnalysisConsentSourceHead maxRevokedHead =
            revokeAtBoundary.ProposedHead;
        var reenableFromMaximum =
            new AnalysisConsentConfirmationRequest(
                Guid.Parse("30000000-0000-0000-0000-000000000094"),
                source,
                expectedAuthorizationRevision: maximum,
                generation,
                [Selection(AssetA)],
                [AnalysisCapability.MetadataRuleCandidates],
                Policy());
        AnalysisConsentConfirmationDecision cannotReenable =
            AnalysisConsentSourceRules.Confirm(
                reenableFromMaximum,
                AnalysisConsentOperationReadResult.KnownAbsent(),
                AnalysisGenerationCurrentReadResult.Found(generation),
                AnalysisConsentSourceHeadReadResult.Found(maxRevokedHead),
                [Target(AssetA)],
                LaterUtc);
        Assert.Equal(
            AnalysisConsentConfirmationStatus.RevisionConflict,
            cannotReenable.Status);
    }

    private static AnalysisConsentConfirmationDecision Confirm(
        AnalysisConsentConfirmationRequest request,
        IReadOnlyList<AnalysisTargetIdentity> currentTargets,
        DateTimeOffset evaluatedAtUtc) =>
        AnalysisConsentSourceRules.Confirm(
            request,
            AnalysisConsentOperationReadResult.KnownAbsent(),
            AnalysisGenerationCurrentReadResult.Found(request.ExpectedGeneration),
            AnalysisConsentSourceHeadReadResult.KnownAbsent(),
            currentTargets,
            evaluatedAtUtc);

    private static ApprovedSource Approve(
        AnalysisConsentSourceKey? source = null,
        IEnumerable<Guid>? assetIds = null,
        long metadataVersion = 3,
        long? pageOrderVersion = null,
        AnalysisGrantSourceGeneration? generation = null,
        Guid? operationId = null,
        DateTimeOffset? evaluatedAtUtc = null)
    {
        Guid[] ids = (assetIds ?? [AssetA]).ToArray();
        AnalysisConsentSourceKey actualSource =
            source ?? Source("group-a");
        AnalysisGrantSourceGeneration actualGeneration =
            generation ?? Generation();
        DateTimeOffset evaluatedAt =
            evaluatedAtUtc ?? ObservedAtUtc;
        AnalysisConsentTimePolicy policy = Policy();
        var request = new AnalysisConsentConfirmationRequest(
            operationId ?? ConfirmOperationId,
            actualSource,
            expectedAuthorizationRevision: 0,
            actualGeneration,
            ids.Select(assetId => Selection(
                assetId,
                metadataVersion)).ToArray(),
            [AnalysisCapability.MetadataRuleCandidates],
            policy);
        AnalysisTargetIdentity[] targets = ids
            .Select(assetId => Target(
                assetId,
                metadataVersion,
                pageOrderVersion))
            .ToArray();

        AnalysisConsentConfirmationDecision decision =
            Confirm(request, targets, evaluatedAt);
        Assert.Equal(
            AnalysisConsentConfirmationStatus.Apply,
            decision.Status);
        AnalysisConsentSourceHead head = decision.ProposedHead
            ?? throw new InvalidOperationException();
        AnalysisConsentOperationReceipt receipt = decision.ProposedReceipt
            ?? throw new InvalidOperationException();
        return new(
            request,
            actualGeneration,
            head,
            receipt,
            targets);
    }

    private static AnalysisConsentWithdrawalRequest Revocation(
        ApprovedSource approved) =>
        new(
            RevokeOperationId,
            approved.Request.Source,
            approved.Head.AuthorizationRevision,
            RevocationId,
            approved.Head.ApprovalGroupFingerprint
                ?? throw new InvalidOperationException(),
            approved.Head.ApprovalGroupSchemaVersion
                ?? throw new InvalidOperationException());

    private static AnalysisConsentGrantBindingResult BindGrant(
        ApprovedSource approved,
        AnalysisTargetIdentity target,
        AnalysisLocator locator,
        AnalysisCapability capability,
        DateTimeOffset evaluatedAtUtc) =>
        AnalysisConsentSourceRules.BindGrant(
            approved.Request.Source,
            AnalysisConsentSourceHeadReadResult.Found(approved.Head),
            AnalysisConsentOperationReadResult.Found(approved.Receipt),
            approved.Generation,
            target,
            locator,
            capability,
            evaluatedAtUtc);

    private static AnalysisConsentGrantBindingResult BindGrantWithGeneration(
        ApprovedSource approved,
        AnalysisGrantSourceGeneration currentGeneration,
        AnalysisTargetIdentity target) =>
        AnalysisConsentSourceRules.BindGrant(
            approved.Request.Source,
            AnalysisConsentSourceHeadReadResult.Found(approved.Head),
            AnalysisConsentOperationReadResult.Found(approved.Receipt),
            currentGeneration,
            target,
            AnalysisWholeAssetLocator.Instance,
            AnalysisCapability.MetadataRuleCandidates,
            LaterUtc);

    private static AnalysisConsentScope CreateScope(
        AnalysisConsentSourceKey source,
        IEnumerable<Guid> assetIds) =>
        AnalysisConsentScope.Create(
            source,
            assetIds.Select(assetId =>
                new AnalysisConsentScopeEntry(
                    assetId,
                    AnalysisWholeAssetLocator.Instance)),
            [AnalysisCapability.MetadataRuleCandidates],
            Policy());

    private static AnalysisConsentSourceKey Source(
        string sourceId,
        AnalysisGrantSourceKind kind =
            AnalysisGrantSourceKind.ExplicitAssetSelection) =>
        AnalysisConsentSourceKey.Create(
            SpaceId,
            kind,
            sourceId);

    private static AnalysisConsentSelectionExpectation Selection(
        Guid assetId,
        long metadataVersion = 3) =>
        new(
            assetId,
            metadataVersion,
            AnalysisWholeAssetLocator.Instance);

    private static AnalysisTargetIdentity Target(
        Guid assetId,
        long metadataVersion = 3,
        long? pageOrderVersion = null,
        string sourceSha256 = "") =>
        AnalysisTargetIdentity.Create(
            SpaceId,
            assetId,
            sourceSha256.Length == 0
                ? SourceSha
                : sourceSha256,
            metadataVersion,
            pageOrderVersion,
            lifecycleVersion: 1);

    private static AnalysisConsentTimePolicy Policy() =>
        new(
            ObservedAtUtc.AddMinutes(-30),
            ObservedAtUtc.AddHours(2));

    private static AnalysisGrantSourceGeneration Generation(
        long sourceRevision = 7,
        long restoreGeneration = 1,
        long revocationGeneration = 0) =>
        new(
            SpaceId,
            sourceRevision,
            restoreGeneration,
            revocationGeneration);

    private sealed record ApprovedSource(
        AnalysisConsentConfirmationRequest Request,
        AnalysisGrantSourceGeneration Generation,
        AnalysisConsentSourceHead Head,
        AnalysisConsentOperationReceipt Receipt,
        IReadOnlyList<AnalysisTargetIdentity> Targets);
}
