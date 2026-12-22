using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

/// <summary>
/// Pure source decisions. Inputs must already be copied from a verified
/// retained-space read. Apply decisions describe the exact current head and
/// immutable receipt that one future transaction may persist together; they do
/// not grant live authority by themselves.
/// </summary>
public static class AnalysisConsentSourceRules
{
    public static AnalysisConsentConfirmationDecision Confirm(
        AnalysisConsentConfirmationRequest request,
        AnalysisConsentOperationReadResult operationRead,
        AnalysisGenerationCurrentReadResult currentGenerationRead,
        AnalysisConsentSourceHeadReadResult sourceHeadRead,
        IReadOnlyList<AnalysisTargetIdentity> currentTargets,
        DateTimeOffset evaluatedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(operationRead);
        ArgumentNullException.ThrowIfNull(currentGenerationRead);
        ArgumentNullException.ThrowIfNull(sourceHeadRead);
        ArgumentNullException.ThrowIfNull(currentTargets);

        string effectFingerprint =
            AnalysisConsentSourceCanonicalIdentity
                .ComputeConfirmationEffectFingerprint(request);
        AnalysisConsentScope requestedScope = AnalysisConsentScope.Create(
            request.Source,
            request.Selections.Select(selection =>
                new AnalysisConsentScopeEntry(
                    selection.AssetId,
                    selection.Locator)),
            request.Capabilities,
            request.TimePolicy);
        AnalysisConsentConfirmationDecision? replay =
            CheckOperationReplay(
                request.OperationId,
                request.Source,
                AnalysisConsentOperationKind.Confirm,
                effectFingerprint,
                AnalysisConsentSourceCanonicalIdentity
                    .ComputeScopeFingerprint(requestedScope),
                request.ExpectedAuthorizationRevision,
                request.ExpectedGeneration,
                operationRead);
        if (replay is not null)
        {
            return replay;
        }

        if (!AnalysisConsentContractGuard.IsUtc(evaluatedAtUtc))
        {
            return Rejected(
                AnalysisConsentConfirmationStatus.Unknown,
                AnalysisConsentSourceCode.Unknown);
        }
        if (currentGenerationRead.Status
            == AnalysisGenerationControlReadStatus.Unknown)
        {
            return Rejected(
                AnalysisConsentConfirmationStatus.Unknown,
                currentGenerationRead.ReasonCode
                    ?? AnalysisConsentSourceCode.CurrentGenerationUnknown);
        }
        if (currentGenerationRead.Status
            == AnalysisGenerationControlReadStatus.KnownAbsent)
        {
            return Rejected(
                AnalysisConsentConfirmationStatus
                    .CurrentGenerationNotInitialized,
                AnalysisConsentSourceCode.CurrentGenerationNotInitialized);
        }
        AnalysisGrantSourceGeneration? currentGeneration =
            currentGenerationRead.Generation;
        if (currentGeneration is null
            || currentGeneration != request.ExpectedGeneration)
        {
            return Rejected(
                AnalysisConsentConfirmationStatus.StaleGeneration,
                AnalysisConsentSourceCode.StaleGeneration);
        }

        AnalysisConsentSourceHead? priorHead = null;
        if (sourceHeadRead.Status == AnalysisConsentReadStatus.Unknown)
        {
            return Rejected(
                AnalysisConsentConfirmationStatus.Unknown,
                sourceHeadRead.ReasonCode
                    ?? AnalysisConsentSourceCode.HeadReadUnknown);
        }
        if (sourceHeadRead.Status == AnalysisConsentReadStatus.Found)
        {
            priorHead = sourceHeadRead.Head;
            if (priorHead is null || priorHead.Source != request.Source)
            {
                return Rejected(
                    AnalysisConsentConfirmationStatus.Unknown,
                    AnalysisConsentSourceCode.Unknown);
            }
            if (priorHead.AuthorizationRevision
                != request.ExpectedAuthorizationRevision)
            {
                return Rejected(
                    AnalysisConsentConfirmationStatus.RevisionConflict,
                    AnalysisConsentSourceCode.RevisionConflict);
            }
            if (evaluatedAtUtc < priorHead.ChangedAtUtc)
            {
                return Rejected(
                    AnalysisConsentConfirmationStatus.Unknown,
                    AnalysisConsentSourceCode.TimeRegression);
            }
        }
        else if (request.ExpectedAuthorizationRevision != 0)
        {
            return Rejected(
                AnalysisConsentConfirmationStatus.RevisionConflict,
                AnalysisConsentSourceCode.RevisionConflict);
        }

        if (!IsSupportedScope(requestedScope))
        {
            return Rejected(
                AnalysisConsentConfirmationStatus.ScopeUnsupported,
                AnalysisConsentSourceCode.ScopeUnsupported);
        }
        if (!requestedScope.TimePolicy.Includes(evaluatedAtUtc))
        {
            return Rejected(
                AnalysisConsentConfirmationStatus.TimeInactive,
                AnalysisConsentSourceCode.TimeInactive);
        }
        if (!CurrentTargetsMatch(request, currentTargets))
        {
            return Rejected(
                AnalysisConsentConfirmationStatus.StaleSelection,
                AnalysisConsentSourceCode.StaleSelection);
        }

        long priorRevision = priorHead?.AuthorizationRevision ?? 0;
        if (priorRevision
            >= AnalysisConsentRevisionLimits
                .MaximumActiveAuthorizationRevision)
        {
            return Rejected(
                AnalysisConsentConfirmationStatus.RevisionConflict,
                AnalysisConsentSourceCode.RevisionConflict);
        }
        AnalysisConsentSourceHead proposedHead =
            AnalysisConsentSourceHead.Active(
                requestedScope,
                priorRevision + 1,
                request.OperationId,
                currentGeneration,
                evaluatedAtUtc);
        AnalysisConsentOperationReceipt proposedReceipt =
            AnalysisConsentOperationReceipt.Confirmed(
                request.OperationId,
                effectFingerprint,
                priorRevision,
                requestedScope,
                currentGeneration,
                evaluatedAtUtc);
        return AnalysisConsentConfirmationDecision.Apply(
            proposedHead,
            proposedReceipt);
    }

    /// <summary>
    /// Source-local withdrawal. This is deliberately separate from the
    /// whole-space grant revocation path and never advances the global
    /// RevocationGeneration or another source head.
    /// </summary>
    public static AnalysisConsentWithdrawalDecision Withdraw(
        AnalysisConsentWithdrawalRequest request,
        AnalysisConsentOperationReadResult operationRead,
        AnalysisConsentSourceHeadReadResult sourceHeadRead,
        DateTimeOffset withdrawnAtUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(operationRead);
        ArgumentNullException.ThrowIfNull(sourceHeadRead);

        string effectFingerprint =
            AnalysisConsentSourceCanonicalIdentity
                .ComputeWithdrawalEffectFingerprint(request);
        AnalysisConsentOperationReceipt? historicalReceipt =
            CheckOperationReplayReceipt(
                request,
                operationRead,
                out AnalysisConsentWithdrawalDecision? rejection);
        if (rejection is not null)
        {
            return rejection;
        }
        if (historicalReceipt is not null)
        {
            return AnalysisConsentWithdrawalDecision.HistoricalReplay(
                historicalReceipt);
        }

        if (!AnalysisConsentContractGuard.IsUtc(withdrawnAtUtc))
        {
            return Rejected(
                AnalysisConsentWithdrawalStatus.Unknown,
                AnalysisConsentSourceCode.Unknown);
        }
        if (sourceHeadRead.Status == AnalysisConsentReadStatus.Unknown)
        {
            return Rejected(
                AnalysisConsentWithdrawalStatus.Unknown,
                sourceHeadRead.ReasonCode
                    ?? AnalysisConsentSourceCode.HeadReadUnknown);
        }
        if (sourceHeadRead.Status == AnalysisConsentReadStatus.KnownAbsent)
        {
            return Rejected(
                AnalysisConsentWithdrawalStatus.NotFound,
                AnalysisConsentSourceCode.SourceNotFound);
        }

        AnalysisConsentSourceHead? currentHead = sourceHeadRead.Head;
        if (currentHead is null || currentHead.Source != request.Source)
        {
            return Rejected(
                AnalysisConsentWithdrawalStatus.Unknown,
                AnalysisConsentSourceCode.Unknown);
        }
        if (currentHead.AuthorizationRevision
            != request.ExpectedAuthorizationRevision)
        {
            return Rejected(
                AnalysisConsentWithdrawalStatus.RevisionConflict,
                AnalysisConsentSourceCode.RevisionConflict);
        }
        if (currentHead.State == AnalysisConsentHeadState.Revoked)
        {
            return Rejected(
                AnalysisConsentWithdrawalStatus.AlreadyRevoked,
                AnalysisConsentSourceCode.AlreadyRevoked);
        }
        if (withdrawnAtUtc < currentHead.ChangedAtUtc)
        {
            return Rejected(
                AnalysisConsentWithdrawalStatus.Unknown,
                AnalysisConsentSourceCode.TimeRegression);
        }
        if (currentHead.ApprovedScope
                is not AnalysisConsentScope currentScope
            || !string.Equals(
                AnalysisConsentSourceCanonicalIdentity
                    .ComputeScopeFingerprint(currentScope),
                request.ExpectedGroupFingerprint,
                StringComparison.Ordinal)
            || request.ExpectedGroupSchemaVersion
                != currentHead.ApprovalGroupSchemaVersion)
        {
            return Rejected(
                AnalysisConsentWithdrawalStatus.RevisionConflict,
                AnalysisConsentSourceCode.RevisionConflict);
        }
        if (currentHead.AuthorizationRevision
            >= AnalysisConsentRevisionLimits.MaximumAuthorizationRevision)
        {
            return Rejected(
                AnalysisConsentWithdrawalStatus.RevisionConflict,
                AnalysisConsentSourceCode.RevisionConflict);
        }

        AnalysisConsentSourceHead proposedHead =
            AnalysisConsentSourceHead.Revoked(
                request.Source,
                currentHead.AuthorizationRevision + 1,
                request.WithdrawalId,
                currentHead.ApprovalOperationId
                    ?? throw AnalysisConsentContractGuard.Invalid(),
                currentHead.ApprovalGroupFingerprint
                    ?? throw AnalysisConsentContractGuard.Invalid(),
                currentHead.ApprovalGroupSchemaVersion
                    ?? throw AnalysisConsentContractGuard.Invalid(),
                currentHead.Generation,
                withdrawnAtUtc);
        AnalysisConsentOperationReceipt proposedReceipt =
            AnalysisConsentOperationReceipt.Revoked(
                request.OperationId,
                effectFingerprint,
                currentHead.AuthorizationRevision,
                request.Source,
                request.WithdrawalId,
                currentHead.ApprovalGroupFingerprint
                    ?? throw AnalysisConsentContractGuard.Invalid(),
                currentHead.ApprovalGroupSchemaVersion
                    ?? throw AnalysisConsentContractGuard.Invalid(),
                currentHead.Generation,
                withdrawnAtUtc);
        return AnalysisConsentWithdrawalDecision.Apply(
            proposedHead,
            proposedReceipt);
    }

    /// <summary>
    /// Produces the current-target/current-generation binding needed for a new
    /// grant. It never compares the source scope to a metadata version from an
    /// earlier confirmation and never turns a historical receipt into authority.
    /// A restored row retaining an old SpaceId cannot satisfy this binding when
    /// the active current tuple/target use a new SpaceId; no restore epoch is
    /// introduced here. An Eligible result is only a pure scope/data match: a
    /// future grant write must recheck it in the same transaction and constrain
    /// grant expiry to the approved window. The current validator is not yet
    /// wired to per-source revocation.
    /// </summary>
    public static AnalysisConsentGrantBindingResult BindGrant(
        AnalysisConsentSourceKey source,
        AnalysisConsentSourceHeadReadResult sourceHeadRead,
        AnalysisConsentOperationReadResult approvalReceiptRead,
        AnalysisGrantSourceGeneration currentGeneration,
        AnalysisTargetIdentity currentTarget,
        AnalysisLocator locator,
        AnalysisCapability capability,
        DateTimeOffset evaluatedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sourceHeadRead);
        ArgumentNullException.ThrowIfNull(approvalReceiptRead);
        ArgumentNullException.ThrowIfNull(currentGeneration);
        ArgumentNullException.ThrowIfNull(currentTarget);
        ArgumentNullException.ThrowIfNull(locator);

        if (sourceHeadRead.Status == AnalysisConsentReadStatus.Unknown)
        {
            return BindingRejected(
                AnalysisConsentGrantBindingStatus.Unknown,
                sourceHeadRead.ReasonCode
                    ?? AnalysisConsentSourceCode.HeadReadUnknown);
        }
        if (sourceHeadRead.Status == AnalysisConsentReadStatus.KnownAbsent)
        {
            return BindingRejected(
                AnalysisConsentGrantBindingStatus.NotApproved,
                AnalysisConsentSourceCode.GrantNotApproved);
        }
        AnalysisConsentSourceHead? head = sourceHeadRead.Head;
        if (head is null)
        {
            return BindingRejected(
                AnalysisConsentGrantBindingStatus.Unknown,
                AnalysisConsentSourceCode.Unknown);
        }
        if (head.Source != source)
        {
            return BindingRejected(
                AnalysisConsentGrantBindingStatus.Unknown,
                AnalysisConsentSourceCode.Unknown);
        }
        if (head.State != AnalysisConsentHeadState.Active
            || head.ApprovedScope is not AnalysisConsentScope scope)
        {
            return BindingRejected(
                AnalysisConsentGrantBindingStatus.NotApproved,
                AnalysisConsentSourceCode.GrantNotApproved);
        }
        if (approvalReceiptRead.Status == AnalysisConsentReadStatus.Unknown)
        {
            return BindingRejected(
                AnalysisConsentGrantBindingStatus.Unknown,
                approvalReceiptRead.ReasonCode
                    ?? AnalysisConsentSourceCode.OperationReadUnknown);
        }
        AnalysisConsentOperationReceipt? approvalReceipt =
            approvalReceiptRead.Receipt;
        if (approvalReceiptRead.Status
                != AnalysisConsentReadStatus.Found
            || approvalReceipt is null
            || approvalReceipt.Kind
                != AnalysisConsentOperationKind.Confirm
            || head.ApprovalOperationId is not Guid approvalOperationId
            || approvalReceipt.OperationId != approvalOperationId
            || approvalReceipt.Source != head.Source
            || approvalReceipt.PriorAuthorizationRevision
                != head.AuthorizationRevision - 1
            || approvalReceipt.ResultAuthorizationRevision
                != head.AuthorizationRevision
            || approvalReceipt.Generation != head.Generation
            || head.ChangedAtUtc != approvalReceipt.RecordedAtUtc
            || approvalReceipt.ApprovedScope
                is not AnalysisConsentScope receiptScope
            || head.ApprovalGroupFingerprint
                is not string headGroupFingerprint
            || head.ApprovalGroupSchemaVersion is not int headGroupSchemaVersion
            || headGroupSchemaVersion
                != AnalysisConsentScope.CurrentSchemaVersion
            || approvalReceipt.GroupSchemaVersion
                != headGroupSchemaVersion
            || !string.Equals(
                approvalReceipt.GroupFingerprint,
                headGroupFingerprint,
                StringComparison.Ordinal)
            || !string.Equals(
                AnalysisConsentSourceCanonicalIdentity
                    .ComputeScopeFingerprint(scope),
                headGroupFingerprint,
                StringComparison.Ordinal)
            || !string.Equals(
                AnalysisConsentSourceCanonicalIdentity
                    .ComputeScopeFingerprint(receiptScope),
                headGroupFingerprint,
                StringComparison.Ordinal))
        {
            return BindingRejected(
                AnalysisConsentGrantBindingStatus.Unknown,
                AnalysisConsentSourceCode.ApprovalReceiptMismatch);
        }
        if (head.Generation != currentGeneration)
        {
            return BindingRejected(
                AnalysisConsentGrantBindingStatus.ApprovalGenerationMismatch,
                AnalysisConsentSourceCode.ApprovalGenerationMismatch);
        }
        if (!AnalysisConsentContractGuard.IsUtc(evaluatedAtUtc))
        {
            return BindingRejected(
                AnalysisConsentGrantBindingStatus.Unknown,
                AnalysisConsentSourceCode.Unknown);
        }
        if (evaluatedAtUtc < approvalReceipt.RecordedAtUtc)
        {
            return BindingRejected(
                AnalysisConsentGrantBindingStatus.TimeInactive,
                AnalysisConsentSourceCode.TimeRegression);
        }
        if (currentTarget.PageOrderVersion is not null)
        {
            return BindingRejected(
                AnalysisConsentGrantBindingStatus.ConsumerUnsupported,
                AnalysisConsentSourceCode.ConsumerUnsupported);
        }
        if (!IsSupportedScope(scope)
            || !scope.Capabilities.Contains(capability))
        {
            return BindingRejected(
                AnalysisConsentGrantBindingStatus.ScopeMismatch,
                AnalysisConsentSourceCode.ScopeUnsupported);
        }
        if (!scope.Entries.Any(entry =>
                entry.AssetId == currentTarget.AssetId
                && entry.Locator == locator)
            || source.SpaceId != currentGeneration.SpaceId
            || currentTarget.SpaceId != source.SpaceId)
        {
            return BindingRejected(
                AnalysisConsentGrantBindingStatus.ScopeMismatch,
                AnalysisConsentSourceCode.GrantScopeMismatch);
        }
        if (!scope.TimePolicy.Includes(evaluatedAtUtc))
        {
            return BindingRejected(
                AnalysisConsentGrantBindingStatus.TimeInactive,
                AnalysisConsentSourceCode.TimeInactive);
        }

        var grantSource = new AnalysisGrantSource(
            head.Source.Kind,
            head.Source.SourceId,
            currentGeneration.SourceRevision);
        return AnalysisConsentGrantBindingResult.Eligible(
            new AnalysisConsentGrantBinding(
                head.Source,
                head.AuthorizationRevision,
                grantSource,
                currentTarget,
                locator,
                capability,
                currentGeneration,
                approvalOperationId,
                headGroupFingerprint,
                headGroupSchemaVersion));
    }

    private static AnalysisConsentConfirmationDecision? CheckOperationReplay(
        Guid operationId,
        AnalysisConsentSourceKey source,
        AnalysisConsentOperationKind kind,
        string effectFingerprint,
        string groupFingerprint,
        long expectedAuthorizationRevision,
        AnalysisGrantSourceGeneration expectedGeneration,
        AnalysisConsentOperationReadResult operationRead)
    {
        if (operationRead.Status == AnalysisConsentReadStatus.Unknown)
        {
            return Rejected(
                AnalysisConsentConfirmationStatus.Unknown,
                operationRead.ReasonCode
                    ?? AnalysisConsentSourceCode.OperationReadUnknown);
        }
        if (operationRead.Status == AnalysisConsentReadStatus.KnownAbsent)
        {
            return null;
        }
        AnalysisConsentOperationReceipt? receipt = operationRead.Receipt;
        if (receipt is null
            || receipt.OperationId != operationId
            || receipt.Source != source
            || receipt.Kind != kind
            || receipt.PriorAuthorizationRevision
                != expectedAuthorizationRevision
            || receipt.Generation != expectedGeneration
            || !string.Equals(
                receipt.EffectFingerprint,
                effectFingerprint,
                StringComparison.Ordinal)
            || receipt.GroupSchemaVersion
                != AnalysisConsentScope.CurrentSchemaVersion
            || receipt.ApprovedScope
                is not AnalysisConsentScope receiptScope
            || !string.Equals(
                receipt.GroupFingerprint,
                groupFingerprint,
                StringComparison.Ordinal)
            || !string.Equals(
                AnalysisConsentSourceCanonicalIdentity
                    .ComputeScopeFingerprint(receiptScope),
                groupFingerprint,
                StringComparison.Ordinal))
        {
            return AnalysisConsentConfirmationDecision.Rejected(
                AnalysisConsentConfirmationStatus.Conflict,
                AnalysisConsentSourceCode.EffectConflict);
        }
        return AnalysisConsentConfirmationDecision.HistoricalReplay(
            receipt);
    }

    private static AnalysisConsentOperationReceipt? CheckOperationReplayReceipt(
        AnalysisConsentWithdrawalRequest request,
        AnalysisConsentOperationReadResult operationRead,
        out AnalysisConsentWithdrawalDecision? rejection)
    {
        rejection = null;
        if (operationRead.Status == AnalysisConsentReadStatus.Unknown)
        {
            rejection = Rejected(
                AnalysisConsentWithdrawalStatus.Unknown,
                operationRead.ReasonCode
                    ?? AnalysisConsentSourceCode.OperationReadUnknown);
            return null;
        }
        if (operationRead.Status == AnalysisConsentReadStatus.KnownAbsent)
        {
            return null;
        }
        AnalysisConsentOperationReceipt? receipt = operationRead.Receipt;
        if (receipt is null
            || receipt.OperationId != request.OperationId
            || receipt.Source != request.Source
            || receipt.Kind != AnalysisConsentOperationKind.Revoke
            || receipt.WithdrawalId != request.WithdrawalId
            || receipt.PriorAuthorizationRevision
                != request.ExpectedAuthorizationRevision
            || !string.Equals(
                receipt.GroupFingerprint,
                request.ExpectedGroupFingerprint,
                StringComparison.Ordinal)
            || receipt.GroupSchemaVersion
                != request.ExpectedGroupSchemaVersion
            || !string.Equals(
                receipt.EffectFingerprint,
                AnalysisConsentSourceCanonicalIdentity
                    .ComputeWithdrawalEffectFingerprint(
                        new AnalysisConsentWithdrawalRequest(
                            receipt.OperationId,
                            receipt.Source,
                            receipt.PriorAuthorizationRevision,
                            receipt.WithdrawalId
                                ?? throw AnalysisConsentContractGuard
                                    .Invalid(),
                            receipt.GroupFingerprint,
                            receipt.GroupSchemaVersion)),
                StringComparison.Ordinal))
        {
            rejection = Rejected(
                AnalysisConsentWithdrawalStatus.Conflict,
                AnalysisConsentSourceCode.EffectConflict);
            return null;
        }
        return receipt;
    }

    private static bool CurrentTargetsMatch(
        AnalysisConsentConfirmationRequest request,
        IReadOnlyList<AnalysisTargetIdentity> currentTargets)
    {
        if (currentTargets.Count != request.Selections.Count)
        {
            return false;
        }
        var byAsset = new Dictionary<Guid, AnalysisTargetIdentity>();
        foreach (AnalysisTargetIdentity? target in currentTargets)
        {
            if (target is null || !byAsset.TryAdd(target.AssetId, target))
            {
                return false;
            }
        }
        foreach (AnalysisConsentSelectionExpectation selection
                 in request.Selections)
        {
            if (!byAsset.TryGetValue(selection.AssetId, out var target)
                || target.AssetId != selection.AssetId
                || target.SpaceId != request.Source.SpaceId
                || target.MetadataVersion
                    != selection.ExpectedMetadataVersion)
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsSupportedScope(AnalysisConsentScope scope) =>
        scope.Source.Kind
            == AnalysisGrantSourceKind.ExplicitAssetSelection
        && scope.Capabilities.Count == 1
        && scope.Capabilities[0]
            == AnalysisCapability.MetadataRuleCandidates
        && scope.Entries.All(entry =>
            entry.Locator is AnalysisWholeAssetLocator);

    private static AnalysisConsentConfirmationDecision Rejected(
        AnalysisConsentConfirmationStatus status,
        string reasonCode) =>
        AnalysisConsentConfirmationDecision.Rejected(status, reasonCode);

    private static AnalysisConsentWithdrawalDecision Rejected(
        AnalysisConsentWithdrawalStatus status,
        string reasonCode) =>
        AnalysisConsentWithdrawalDecision.Rejected(status, reasonCode);

    private static AnalysisConsentGrantBindingResult BindingRejected(
        AnalysisConsentGrantBindingStatus status,
        string reasonCode) =>
        AnalysisConsentGrantBindingResult.Rejected(status, reasonCode);
}
