using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

public static class AnalysisConsentSourceCode
{
    public const string InvalidRequest =
        "analysis.consent.invalid_request";
    public const string OperationReadUnknown =
        "analysis.consent.operation_read_unknown";
    public const string HeadReadUnknown =
        "analysis.consent.head_read_unknown";
    public const string CurrentGenerationUnknown =
        "analysis.consent.current_generation_unknown";
    public const string CurrentGenerationNotInitialized =
        "analysis.consent.current_generation_not_initialized";
    public const string StaleGeneration =
        "analysis.consent.stale_generation";
    public const string ApprovalGenerationMismatch =
        "analysis.consent.approval_generation_mismatch";
    public const string ApprovalReceiptMismatch =
        "analysis.consent.approval_receipt_mismatch";
    public const string StaleSelection =
        "analysis.consent.stale_selection";
    public const string ScopeUnsupported =
        "analysis.consent.scope_unsupported";
    public const string GrantScopeMismatch =
        "analysis.consent.grant_scope_mismatch";
    public const string ConsumerUnsupported =
        "analysis.consent.consumer_unsupported";
    public const string TimeInactive =
        "analysis.consent.time_inactive";
    public const string TimeRegression =
        "analysis.consent.time_regression";
    public const string EffectConflict =
        "analysis.consent.effect_conflict";
    public const string RevisionConflict =
        "analysis.consent.revision_conflict";
    public const string SourceNotFound =
        "analysis.consent.source_not_found";
    public const string AlreadyRevoked =
        "analysis.consent.already_revoked";
    public const string GrantNotApproved =
        "analysis.consent.grant_not_approved";
    public const string Unknown = "analysis.consent.unknown";
}

public static class AnalysisConsentRevisionLimits
{
    /// <summary>
    /// Highest revision the source system represents. Only the terminal revoked
    /// state can occupy this value.
    /// </summary>
    public const long MaximumAuthorizationRevision = long.MaxValue;

    /// <summary>
    /// Highest revision for an active source or future normal grant.
    /// </summary>
    public const long MaximumActiveAuthorizationRevision =
        MaximumAuthorizationRevision - 1;
}

public enum AnalysisConsentReadStatus
{
    Found,
    KnownAbsent,
    Unknown
}

public enum AnalysisConsentOperationKind
{
    Confirm,
    /// <summary>Source-local withdrawal, never the existing whole-space grant revoke.</summary>
    Revoke
}

public enum AnalysisConsentHeadState
{
    Active,
    /// <summary>The source is revoked and cannot source a live grant.</summary>
    Revoked
}

public enum AnalysisConsentConfirmationStatus
{
    Apply,
    HistoricalReplay,
    Conflict,
    RevisionConflict,
    CurrentGenerationNotInitialized,
    StaleGeneration,
    StaleSelection,
    ScopeUnsupported,
    TimeInactive,
    Unknown
}

public enum AnalysisConsentWithdrawalStatus
{
    Apply,
    HistoricalReplay,
    Conflict,
    AlreadyRevoked,
    NotFound,
    RevisionConflict,
    Unknown
}

public enum AnalysisConsentGrantBindingStatus
{
    Eligible,
    NotApproved,
    ApprovalGenerationMismatch,
    TimeInactive,
    ScopeMismatch,
    ConsumerUnsupported,
    Unknown
}

public sealed record AnalysisConsentSourceKey
{
    private AnalysisConsentSourceKey(
        Guid spaceId,
        AnalysisGrantSourceKind kind,
        string sourceId)
    {
        SpaceId = spaceId;
        Kind = kind;
        SourceId = sourceId;
    }

    public Guid SpaceId { get; }

    public AnalysisGrantSourceKind Kind { get; }

    public string SourceId { get; }

    public static AnalysisConsentSourceKey Create(
        Guid spaceId,
        AnalysisGrantSourceKind kind,
        string sourceId)
    {
        if (spaceId == Guid.Empty
            || !Enum.IsDefined(kind)
            || sourceId is null
            || sourceId != sourceId.Trim()
            || !AnalysisConsentContractGuard.IsToken(sourceId, 256))
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        return new(spaceId, kind, sourceId);
    }
}

public sealed record AnalysisConsentTimePolicy
{
    public AnalysisConsentTimePolicy(
        DateTimeOffset startsAtUtc,
        DateTimeOffset expiresAtUtc)
    {
        if (!AnalysisConsentContractGuard.IsUtc(startsAtUtc)
            || !AnalysisConsentContractGuard.IsUtc(expiresAtUtc)
            || expiresAtUtc <= startsAtUtc)
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        StartsAtUtc = startsAtUtc;
        ExpiresAtUtc = expiresAtUtc;
    }

    public DateTimeOffset StartsAtUtc { get; }

    public DateTimeOffset ExpiresAtUtc { get; }

    public bool Includes(DateTimeOffset value) =>
        AnalysisConsentContractGuard.IsUtc(value)
        && value >= StartsAtUtc
        && value < ExpiresAtUtc;
}

public sealed record AnalysisConsentSelectionExpectation
{
    public AnalysisConsentSelectionExpectation(
        Guid assetId,
        long expectedMetadataVersion,
        AnalysisLocator locator)
    {
        if (assetId == Guid.Empty
            || expectedMetadataVersion < 0
            || locator is null
            || !AnalysisConsentContractGuard.IsKnownLocator(locator))
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        AssetId = assetId;
        ExpectedMetadataVersion = expectedMetadataVersion;
        Locator = locator;
    }

    public Guid AssetId { get; }

    /// <summary>
    /// A confirmation-time staleness guard. This value is deliberately absent
    /// from the durable approved scope and does not lock later metadata changes.
    /// </summary>
    public long ExpectedMetadataVersion { get; }

    public AnalysisLocator Locator { get; }
}

public sealed record AnalysisConsentScopeEntry
{
    public AnalysisConsentScopeEntry(
        Guid assetId,
        AnalysisLocator locator)
    {
        if (assetId == Guid.Empty
            || locator is null
            || !AnalysisConsentContractGuard.IsKnownLocator(locator))
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        AssetId = assetId;
        Locator = locator;
    }

    public Guid AssetId { get; }

    public AnalysisLocator Locator { get; }
}

public sealed record AnalysisConsentScope
{
    public const int CurrentSchemaVersion = 1;

    private AnalysisConsentScope(
        AnalysisConsentSourceKey source,
        IReadOnlyList<AnalysisConsentScopeEntry> entries,
        IReadOnlyList<AnalysisCapability> capabilities,
        AnalysisConsentTimePolicy timePolicy)
    {
        Source = source;
        Entries = entries;
        Capabilities = capabilities;
        TimePolicy = timePolicy;
    }

    public AnalysisConsentSourceKey Source { get; }

    public IReadOnlyList<AnalysisConsentScopeEntry> Entries { get; }

    public IReadOnlyList<AnalysisCapability> Capabilities { get; }

    public AnalysisConsentTimePolicy TimePolicy { get; }

    public static AnalysisConsentScope Create(
        AnalysisConsentSourceKey source,
        IEnumerable<AnalysisConsentScopeEntry> entries,
        IEnumerable<AnalysisCapability> capabilities,
        AnalysisConsentTimePolicy timePolicy)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(timePolicy);
        return new(
            source,
            AnalysisConsentContractGuard.NormalizeEntries(entries),
            AnalysisConsentContractGuard.NormalizeCapabilities(capabilities),
            timePolicy);
    }
}

public sealed record AnalysisConsentConfirmationRequest
{
    public AnalysisConsentConfirmationRequest(
        Guid operationId,
        AnalysisConsentSourceKey source,
        long expectedAuthorizationRevision,
        AnalysisGrantSourceGeneration expectedGeneration,
        IEnumerable<AnalysisConsentSelectionExpectation> selections,
        IEnumerable<AnalysisCapability> capabilities,
        AnalysisConsentTimePolicy timePolicy)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(expectedGeneration);
        ArgumentNullException.ThrowIfNull(timePolicy);
        if (operationId == Guid.Empty
            || expectedAuthorizationRevision < 0
            || expectedAuthorizationRevision
                > AnalysisConsentRevisionLimits.MaximumAuthorizationRevision
            || expectedGeneration.SpaceId != source.SpaceId)
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        OperationId = operationId;
        Source = source;
        ExpectedAuthorizationRevision = expectedAuthorizationRevision;
        ExpectedGeneration = expectedGeneration;
        Selections =
            AnalysisConsentContractGuard.NormalizeExpectations(selections);
        Capabilities =
            AnalysisConsentContractGuard.NormalizeCapabilities(capabilities);
        TimePolicy = timePolicy;
    }

    public Guid OperationId { get; }

    public AnalysisConsentSourceKey Source { get; }

    public long ExpectedAuthorizationRevision { get; }

    public AnalysisGrantSourceGeneration ExpectedGeneration { get; }

    public IReadOnlyList<AnalysisConsentSelectionExpectation> Selections
    {
        get;
    }

    public IReadOnlyList<AnalysisCapability> Capabilities { get; }

    public AnalysisConsentTimePolicy TimePolicy { get; }
}

/// <summary>
/// CAS request for one source head. It deliberately has no whole-space
/// RevocationGeneration field.
/// </summary>
public sealed record AnalysisConsentWithdrawalRequest
{
    public AnalysisConsentWithdrawalRequest(
        Guid operationId,
        AnalysisConsentSourceKey source,
        long expectedAuthorizationRevision,
        Guid withdrawalId,
        string expectedGroupFingerprint,
        int expectedGroupSchemaVersion)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (operationId == Guid.Empty
            || expectedAuthorizationRevision <= 0
            || expectedAuthorizationRevision
                > AnalysisConsentRevisionLimits.MaximumAuthorizationRevision
            || withdrawalId == Guid.Empty
            || !AnalysisConsentContractGuard.IsSha256(
                expectedGroupFingerprint)
            || expectedGroupSchemaVersion <= 0)
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        OperationId = operationId;
        Source = source;
        ExpectedAuthorizationRevision = expectedAuthorizationRevision;
        WithdrawalId = withdrawalId;
        ExpectedGroupFingerprint =
            expectedGroupFingerprint.ToUpperInvariant();
        ExpectedGroupSchemaVersion = expectedGroupSchemaVersion;
    }

    public Guid OperationId { get; }

    public AnalysisConsentSourceKey Source { get; }

    public long ExpectedAuthorizationRevision { get; }

    public Guid WithdrawalId { get; }

    public string ExpectedGroupFingerprint { get; }

    public int ExpectedGroupSchemaVersion { get; }
}

public sealed record AnalysisConsentSourceHead
{
    private AnalysisConsentSourceHead(
        AnalysisConsentSourceKey source,
        long authorizationRevision,
        AnalysisConsentHeadState state,
        AnalysisConsentScope? approvedScope,
        Guid? withdrawalId,
        Guid? approvalOperationId,
        string? approvalGroupFingerprint,
        int? approvalGroupSchemaVersion,
        AnalysisGrantSourceGeneration generation,
        DateTimeOffset changedAtUtc)
    {
        Source = source;
        AuthorizationRevision = authorizationRevision;
        State = state;
        ApprovedScope = approvedScope;
        WithdrawalId = withdrawalId;
        ApprovalOperationId = approvalOperationId;
        ApprovalGroupFingerprint = approvalGroupFingerprint;
        ApprovalGroupSchemaVersion = approvalGroupSchemaVersion;
        Generation = generation;
        ChangedAtUtc = changedAtUtc;
    }

    public AnalysisConsentSourceKey Source { get; }

    public long AuthorizationRevision { get; }

    public AnalysisConsentHeadState State { get; }

    public AnalysisConsentScope? ApprovedScope { get; }

    public Guid? WithdrawalId { get; }

    public Guid? ApprovalOperationId { get; }

    public string? ApprovalGroupFingerprint { get; }

    public int? ApprovalGroupSchemaVersion { get; }

    public AnalysisGrantSourceGeneration Generation { get; }

    public DateTimeOffset ChangedAtUtc { get; }

    public static AnalysisConsentSourceHead Active(
        AnalysisConsentScope scope,
        long authorizationRevision,
        Guid approvalOperationId,
        AnalysisGrantSourceGeneration generation,
        DateTimeOffset changedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(generation);
        if (authorizationRevision <= 0
            || authorizationRevision
                > AnalysisConsentRevisionLimits
                    .MaximumActiveAuthorizationRevision
            || approvalOperationId == Guid.Empty
            || generation.SpaceId != scope.Source.SpaceId
            || !AnalysisConsentContractGuard.IsUtc(changedAtUtc)
            || !scope.TimePolicy.Includes(changedAtUtc))
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        string approvalGroupFingerprint =
            AnalysisConsentSourceCanonicalIdentity
                .ComputeScopeFingerprint(scope);
        return new(
            scope.Source,
            authorizationRevision,
            AnalysisConsentHeadState.Active,
            scope,
            withdrawalId: null,
            approvalOperationId,
            approvalGroupFingerprint,
            AnalysisConsentScope.CurrentSchemaVersion,
            generation,
            changedAtUtc);
    }

    public static AnalysisConsentSourceHead Revoked(
        AnalysisConsentSourceKey source,
        long authorizationRevision,
        Guid withdrawalId,
        Guid approvalOperationId,
        string approvalGroupFingerprint,
        int approvalGroupSchemaVersion,
        AnalysisGrantSourceGeneration generation,
        DateTimeOffset changedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(generation);
        if (authorizationRevision <= 0
            || authorizationRevision
                > AnalysisConsentRevisionLimits.MaximumAuthorizationRevision
            || withdrawalId == Guid.Empty
            || approvalOperationId == Guid.Empty
            || !AnalysisConsentContractGuard.IsSha256(
                approvalGroupFingerprint)
            || approvalGroupSchemaVersion <= 0
            || generation.SpaceId != source.SpaceId
            || !AnalysisConsentContractGuard.IsUtc(changedAtUtc))
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        return new(
            source,
            authorizationRevision,
            AnalysisConsentHeadState.Revoked,
            approvedScope: null,
            withdrawalId,
            approvalOperationId,
            approvalGroupFingerprint.ToUpperInvariant(),
            approvalGroupSchemaVersion,
            generation,
            changedAtUtc);
    }
}

public sealed record AnalysisConsentOperationReceipt
{
    private AnalysisConsentOperationReceipt(
        Guid operationId,
        AnalysisConsentSourceKey source,
        AnalysisConsentOperationKind kind,
        string effectFingerprint,
        long priorAuthorizationRevision,
        long resultAuthorizationRevision,
        AnalysisGrantSourceGeneration generation,
        AnalysisConsentScope? approvedScope,
        Guid? withdrawalId,
        string groupFingerprint,
        int groupSchemaVersion,
        DateTimeOffset recordedAtUtc)
    {
        OperationId = operationId;
        Source = source;
        Kind = kind;
        EffectFingerprint = effectFingerprint;
        PriorAuthorizationRevision = priorAuthorizationRevision;
        ResultAuthorizationRevision = resultAuthorizationRevision;
        Generation = generation;
        ApprovedScope = approvedScope;
        WithdrawalId = withdrawalId;
        GroupFingerprint = groupFingerprint;
        GroupSchemaVersion = groupSchemaVersion;
        RecordedAtUtc = recordedAtUtc;
    }

    public Guid OperationId { get; }

    public AnalysisConsentSourceKey Source { get; }

    public AnalysisConsentOperationKind Kind { get; }

    public string EffectFingerprint { get; }

    public long PriorAuthorizationRevision { get; }

    public long ResultAuthorizationRevision { get; }

    public AnalysisGrantSourceGeneration Generation { get; }

    public AnalysisConsentScope? ApprovedScope { get; }

    public Guid? WithdrawalId { get; }

    public string GroupFingerprint { get; }

    public int GroupSchemaVersion { get; }

    public DateTimeOffset RecordedAtUtc { get; }

    public static AnalysisConsentOperationReceipt Confirmed(
        Guid operationId,
        string effectFingerprint,
        long priorAuthorizationRevision,
        AnalysisConsentScope scope,
        AnalysisGrantSourceGeneration generation,
        DateTimeOffset recordedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(generation);
        ValidateOperationIdentity(
            operationId,
            scope.Source,
            effectFingerprint,
            priorAuthorizationRevision,
            AnalysisConsentRevisionLimits
                .MaximumActiveAuthorizationRevision - 1,
            generation);
        if (!AnalysisConsentContractGuard.IsUtc(recordedAtUtc)
            || !scope.TimePolicy.Includes(recordedAtUtc))
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        string groupFingerprint =
            AnalysisConsentSourceCanonicalIdentity
                .ComputeScopeFingerprint(scope);
        return new(
            operationId,
            scope.Source,
            AnalysisConsentOperationKind.Confirm,
            effectFingerprint.ToUpperInvariant(),
            priorAuthorizationRevision,
            priorAuthorizationRevision + 1,
            generation,
            scope,
            withdrawalId: null,
            groupFingerprint,
            AnalysisConsentScope.CurrentSchemaVersion,
            recordedAtUtc);
    }

    public static AnalysisConsentOperationReceipt Revoked(
        Guid operationId,
        string effectFingerprint,
        long priorAuthorizationRevision,
        AnalysisConsentSourceKey source,
        Guid withdrawalId,
        string groupFingerprint,
        int groupSchemaVersion,
        AnalysisGrantSourceGeneration generation,
        DateTimeOffset recordedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(generation);
        ValidateOperationIdentity(
            operationId,
            source,
            effectFingerprint,
            priorAuthorizationRevision,
            AnalysisConsentRevisionLimits.MaximumAuthorizationRevision - 1,
            generation);
        if (priorAuthorizationRevision <= 0
            || withdrawalId == Guid.Empty
            || !AnalysisConsentContractGuard.IsSha256(groupFingerprint)
            || groupSchemaVersion <= 0
            || !AnalysisConsentContractGuard.IsUtc(recordedAtUtc))
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        return new(
            operationId,
            source,
            AnalysisConsentOperationKind.Revoke,
            effectFingerprint.ToUpperInvariant(),
            priorAuthorizationRevision,
            priorAuthorizationRevision + 1,
            generation,
            approvedScope: null,
            withdrawalId,
            groupFingerprint.ToUpperInvariant(),
            groupSchemaVersion,
            recordedAtUtc);
    }

    private static void ValidateOperationIdentity(
        Guid operationId,
        AnalysisConsentSourceKey source,
        string effectFingerprint,
        long priorAuthorizationRevision,
        long maximumPriorAuthorizationRevision,
        AnalysisGrantSourceGeneration generation)
    {
        if (operationId == Guid.Empty
            || source is null
            || !AnalysisConsentContractGuard.IsSha256(effectFingerprint)
            || priorAuthorizationRevision < 0
            || priorAuthorizationRevision
                > maximumPriorAuthorizationRevision
            || generation.SpaceId != source.SpaceId)
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
    }
}

public sealed record AnalysisConsentSourceHeadReadResult
{
    private AnalysisConsentSourceHeadReadResult(
        AnalysisConsentReadStatus status,
        AnalysisConsentSourceHead? head,
        string? reasonCode)
    {
        Status = status;
        Head = head;
        ReasonCode = reasonCode;
    }

    public AnalysisConsentReadStatus Status { get; }

    public AnalysisConsentSourceHead? Head { get; }

    public string? ReasonCode { get; }

    public static AnalysisConsentSourceHeadReadResult Found(
        AnalysisConsentSourceHead head)
    {
        ArgumentNullException.ThrowIfNull(head);
        return new(AnalysisConsentReadStatus.Found, head, reasonCode: null);
    }

    public static AnalysisConsentSourceHeadReadResult KnownAbsent() =>
        new(AnalysisConsentReadStatus.KnownAbsent, null, reasonCode: null);

    public static AnalysisConsentSourceHeadReadResult Unknown(
        string reasonCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        return new(AnalysisConsentReadStatus.Unknown, null, reasonCode);
    }
}

public sealed record AnalysisConsentOperationReadResult
{
    private AnalysisConsentOperationReadResult(
        AnalysisConsentReadStatus status,
        AnalysisConsentOperationReceipt? receipt,
        string? reasonCode)
    {
        Status = status;
        Receipt = receipt;
        ReasonCode = reasonCode;
    }

    public AnalysisConsentReadStatus Status { get; }

    public AnalysisConsentOperationReceipt? Receipt { get; }

    public string? ReasonCode { get; }

    public static AnalysisConsentOperationReadResult Found(
        AnalysisConsentOperationReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        return new(AnalysisConsentReadStatus.Found, receipt, reasonCode: null);
    }

    public static AnalysisConsentOperationReadResult KnownAbsent() =>
        new(AnalysisConsentReadStatus.KnownAbsent, null, reasonCode: null);

    public static AnalysisConsentOperationReadResult Unknown(
        string reasonCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        return new(AnalysisConsentReadStatus.Unknown, null, reasonCode);
    }
}

public sealed record AnalysisConsentConfirmationDecision
{
    private AnalysisConsentConfirmationDecision(
        AnalysisConsentConfirmationStatus status,
        AnalysisConsentSourceHead? proposedHead,
        AnalysisConsentOperationReceipt? proposedReceipt,
        AnalysisConsentOperationReceipt? historicalReceipt,
        string? reasonCode)
    {
        Status = status;
        ProposedHead = proposedHead;
        ProposedReceipt = proposedReceipt;
        HistoricalReceipt = historicalReceipt;
        ReasonCode = reasonCode;
    }

    public AnalysisConsentConfirmationStatus Status { get; }

    public AnalysisConsentSourceHead? ProposedHead { get; }

    public AnalysisConsentOperationReceipt? ProposedReceipt { get; }

    /// <summary>Original ACK only; it is not a current head or live authority.</summary>
    public AnalysisConsentOperationReceipt? HistoricalReceipt { get; }

    public string? ReasonCode { get; }

    internal static AnalysisConsentConfirmationDecision Apply(
        AnalysisConsentSourceHead head,
        AnalysisConsentOperationReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(head);
        ArgumentNullException.ThrowIfNull(receipt);
        if (head.State != AnalysisConsentHeadState.Active
            || receipt.Kind != AnalysisConsentOperationKind.Confirm
            || receipt.Source != head.Source
            || receipt.Generation != head.Generation
            || head.ApprovalOperationId != receipt.OperationId
            || !string.Equals(
                head.ApprovalGroupFingerprint,
                receipt.GroupFingerprint,
                StringComparison.Ordinal)
            || head.ApprovalGroupSchemaVersion
                != receipt.GroupSchemaVersion
            || receipt.ResultAuthorizationRevision
                != head.AuthorizationRevision
            || receipt.PriorAuthorizationRevision
                != head.AuthorizationRevision - 1
            || head.ChangedAtUtc != receipt.RecordedAtUtc
            || !ReferenceEquals(receipt.ApprovedScope, head.ApprovedScope))
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        return new(
            AnalysisConsentConfirmationStatus.Apply,
            head,
            receipt,
            historicalReceipt: null,
            reasonCode: null);
    }

    internal static AnalysisConsentConfirmationDecision HistoricalReplay(
        AnalysisConsentOperationReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (receipt.Kind != AnalysisConsentOperationKind.Confirm)
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        return new(
            AnalysisConsentConfirmationStatus.HistoricalReplay,
            proposedHead: null,
            proposedReceipt: null,
            receipt,
            reasonCode: null);
    }

    internal static AnalysisConsentConfirmationDecision Rejected(
        AnalysisConsentConfirmationStatus status,
        string reasonCode)
    {
        if (status is AnalysisConsentConfirmationStatus.Apply
            or AnalysisConsentConfirmationStatus.HistoricalReplay
            || string.IsNullOrWhiteSpace(reasonCode))
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        return new(
            status,
            proposedHead: null,
            proposedReceipt: null,
            historicalReceipt: null,
            reasonCode);
    }
}

public sealed record AnalysisConsentWithdrawalDecision
{
    private AnalysisConsentWithdrawalDecision(
        AnalysisConsentWithdrawalStatus status,
        AnalysisConsentSourceHead? proposedHead,
        AnalysisConsentOperationReceipt? proposedReceipt,
        AnalysisConsentOperationReceipt? historicalReceipt,
        string? reasonCode)
    {
        Status = status;
        ProposedHead = proposedHead;
        ProposedReceipt = proposedReceipt;
        HistoricalReceipt = historicalReceipt;
        ReasonCode = reasonCode;
    }

    public AnalysisConsentWithdrawalStatus Status { get; }

    public AnalysisConsentSourceHead? ProposedHead { get; }

    public AnalysisConsentOperationReceipt? ProposedReceipt { get; }

    /// <summary>Original ACK only; it is not a current head or live authority.</summary>
    public AnalysisConsentOperationReceipt? HistoricalReceipt { get; }

    public string? ReasonCode { get; }

    internal static AnalysisConsentWithdrawalDecision Apply(
        AnalysisConsentSourceHead head,
        AnalysisConsentOperationReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(head);
        ArgumentNullException.ThrowIfNull(receipt);
        if (head.State != AnalysisConsentHeadState.Revoked
            || receipt.Kind != AnalysisConsentOperationKind.Revoke
            || receipt.Source != head.Source
            || receipt.Generation != head.Generation
            || !string.Equals(
                head.ApprovalGroupFingerprint,
                receipt.GroupFingerprint,
                StringComparison.Ordinal)
            || head.ApprovalGroupSchemaVersion
                != receipt.GroupSchemaVersion
            || receipt.ResultAuthorizationRevision
                != head.AuthorizationRevision
            || receipt.PriorAuthorizationRevision
                != head.AuthorizationRevision - 1
            || head.ChangedAtUtc != receipt.RecordedAtUtc
            || receipt.WithdrawalId != head.WithdrawalId)
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        return new(
            AnalysisConsentWithdrawalStatus.Apply,
            head,
            receipt,
            historicalReceipt: null,
            reasonCode: null);
    }

    internal static AnalysisConsentWithdrawalDecision HistoricalReplay(
        AnalysisConsentOperationReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (receipt.Kind != AnalysisConsentOperationKind.Revoke)
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        return new(
            AnalysisConsentWithdrawalStatus.HistoricalReplay,
            proposedHead: null,
            proposedReceipt: null,
            receipt,
            reasonCode: null);
    }

    internal static AnalysisConsentWithdrawalDecision Rejected(
        AnalysisConsentWithdrawalStatus status,
        string reasonCode)
    {
        if (status is AnalysisConsentWithdrawalStatus.Apply
            or AnalysisConsentWithdrawalStatus.HistoricalReplay
            || string.IsNullOrWhiteSpace(reasonCode))
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        return new(
            status,
            proposedHead: null,
            proposedReceipt: null,
            historicalReceipt: null,
            reasonCode);
    }
}

public sealed record AnalysisConsentGrantBinding
{
    internal AnalysisConsentGrantBinding(
        AnalysisConsentSourceKey sourceKey,
        long authorizationRevision,
        AnalysisGrantSource grantSource,
        AnalysisTargetIdentity currentTarget,
        AnalysisLocator locator,
        AnalysisCapability capability,
        AnalysisGrantSourceGeneration currentGeneration,
        Guid approvalOperationId,
        string approvalGroupFingerprint,
        int approvalGroupSchemaVersion)
    {
        SourceKey = sourceKey;
        AuthorizationRevision = authorizationRevision;
        GrantSource = grantSource;
        CurrentTarget = currentTarget;
        Locator = locator;
        Capability = capability;
        CurrentGeneration = currentGeneration;
        ApprovalOperationId = approvalOperationId;
        ApprovalGroupFingerprint = approvalGroupFingerprint;
        ApprovalGroupSchemaVersion = approvalGroupSchemaVersion;
    }

    public AnalysisConsentSourceKey SourceKey { get; }

    public long AuthorizationRevision { get; }

    public AnalysisGrantSource GrantSource { get; }

    public AnalysisTargetIdentity CurrentTarget { get; }

    public AnalysisLocator Locator { get; }

    public AnalysisCapability Capability { get; }

    public AnalysisGrantSourceGeneration CurrentGeneration { get; }

    public Guid ApprovalOperationId { get; }

    /// <summary>
    /// Identity of the complete immutable group approval. It is not a per-grant
    /// fingerprint and must not be substituted for one.
    /// </summary>
    public string ApprovalGroupFingerprint { get; }

    public int ApprovalGroupSchemaVersion { get; }
}

public sealed record AnalysisConsentGrantBindingResult
{
    private AnalysisConsentGrantBindingResult(
        AnalysisConsentGrantBindingStatus status,
        AnalysisConsentGrantBinding? binding,
        string? reasonCode)
    {
        Status = status;
        Binding = binding;
        ReasonCode = reasonCode;
    }

    public AnalysisConsentGrantBindingStatus Status { get; }

    public AnalysisConsentGrantBinding? Binding { get; }

    public string? ReasonCode { get; }

    internal static AnalysisConsentGrantBindingResult Eligible(
        AnalysisConsentGrantBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        return new(
            AnalysisConsentGrantBindingStatus.Eligible,
            binding,
            reasonCode: null);
    }

    internal static AnalysisConsentGrantBindingResult Rejected(
        AnalysisConsentGrantBindingStatus status,
        string reasonCode)
    {
        if (status == AnalysisConsentGrantBindingStatus.Eligible
            || string.IsNullOrWhiteSpace(reasonCode))
        {
            throw AnalysisConsentContractGuard.Invalid();
        }
        return new(status, binding: null, reasonCode);
    }
}

internal static class AnalysisConsentContractGuard
{
    public static IReadOnlyList<AnalysisConsentScopeEntry>
        NormalizeEntries(
            IEnumerable<AnalysisConsentScopeEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        AnalysisConsentScopeEntry[] ordered = entries
            .OrderBy(entry => entry?.AssetId ?? Guid.Empty)
            .ToArray();
        if (ordered.Length == 0
            || ordered.Any(entry => entry is null)
            || ordered.GroupBy(entry => entry.AssetId).Any(
                group => group.Count() != 1))
        {
            throw Invalid();
        }
        return Array.AsReadOnly(ordered);
    }

    public static IReadOnlyList<AnalysisConsentSelectionExpectation>
        NormalizeExpectations(
            IEnumerable<AnalysisConsentSelectionExpectation> selections)
    {
        ArgumentNullException.ThrowIfNull(selections);
        AnalysisConsentSelectionExpectation[] ordered = selections
            .OrderBy(selection => selection?.AssetId ?? Guid.Empty)
            .ToArray();
        if (ordered.Length == 0
            || ordered.Any(selection => selection is null)
            || ordered.GroupBy(selection => selection.AssetId).Any(
                group => group.Count() != 1))
        {
            throw Invalid();
        }
        return Array.AsReadOnly(ordered);
    }

    public static IReadOnlyList<AnalysisCapability>
        NormalizeCapabilities(
            IEnumerable<AnalysisCapability> capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        AnalysisCapability[] ordered = capabilities
            .Distinct()
            .OrderBy(value => value)
            .ToArray();
        if (ordered.Length == 0
            || ordered.Any(value => !Enum.IsDefined(value)))
        {
            throw Invalid();
        }
        return Array.AsReadOnly(ordered);
    }

    public static bool IsToken(string? value, int maximumLength) =>
        value is not null
        && value.Length > 0
        && value.Length <= maximumLength
        && value == value.Trim()
        && !value.Any(char.IsControl)
        && AnalysisCanonicalJson.IsWellFormedUnicode(value);

    public static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    public static bool IsUtc(DateTimeOffset value) =>
        value != default && value.Offset == TimeSpan.Zero;

    public static bool IsKnownLocator(AnalysisLocator locator) =>
        locator is AnalysisWholeAssetLocator
            or AnalysisPageRegionLocator
            or AnalysisAudioRangeLocator
            or AnalysisFaceRegionLocator;

    public static AnalysisContractException Invalid() =>
        new(
            AnalysisContractCode.InvalidGrant,
            AnalysisConsentSourceCode.InvalidRequest);
}
