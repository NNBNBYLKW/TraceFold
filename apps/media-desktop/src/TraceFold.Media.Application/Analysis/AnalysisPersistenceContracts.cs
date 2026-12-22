using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

public static class AnalysisPersistenceCode
{
    public const string InvalidRequest = "analysis.persistence.invalid_request";
    public const string RequestConflict = "analysis.persistence.request_conflict";
    public const string BindingConflict = "analysis.persistence.binding_conflict";
    public const string Unauthorized = "analysis.persistence.unauthorized";
    public const string RevisionConflict = "analysis.persistence.revision_conflict";
    public const string ClaimMismatch = "analysis.persistence.claim_mismatch";
    public const string LeaseExpired = "analysis.persistence.lease_expired";
    public const string DuplicateConflict = "analysis.persistence.duplicate_conflict";
    public const string ManualHeadConflict = "analysis.persistence.manual_head_conflict";
    public const string Unknown = "analysis.persistence.unknown";
}

public enum AnalysisJobRequestStatus
{
    Created,
    Idempotent,
    Coalesced,
    Conflict,
    BindingConflict,
    NotFound,
    Unauthorized,
    Unknown
}

public sealed record AnalysisJobRequestResult(
    AnalysisJobRequestStatus Status,
    AnalysisJobSnapshot? Snapshot,
    string? ReasonCode);

public enum AnalysisClaimNextStatus
{
    Claimed,
    ClaimReplayed,
    NoEligibleQueuedJob,
    LeaseConflict,
    Unauthorized,
    Unknown
}

public sealed record AnalysisClaimNextResult(
    AnalysisClaimNextStatus Status,
    AnalysisJobSnapshot? Snapshot,
    string? ReasonCode);

public sealed record AnalysisClaimNextRequest
{
    public AnalysisClaimNextRequest(
        Guid claimTransitionId,
        Guid spaceId,
        Guid ownerId,
        Guid ownershipToken,
        DateTimeOffset claimedAtUtc,
        DateTimeOffset expiresAtUtc,
        AnalysisGrantValidationRequest authorization,
        AnalysisGrantSourceGeneration expectedSourceGeneration)
    {
        if (claimTransitionId == Guid.Empty
            || spaceId == Guid.Empty
            || ownerId == Guid.Empty
            || ownershipToken == Guid.Empty
            || claimedAtUtc == default
            || expiresAtUtc <= claimedAtUtc
            || authorization is null
            || authorization.Target is null
            || authorization.Target.SpaceId != spaceId
            || expectedSourceGeneration is null
            || expectedSourceGeneration.SpaceId != spaceId)
        {
            throw InvalidJob();
        }
        ClaimTransitionId = claimTransitionId;
        SpaceId = spaceId;
        OwnerId = ownerId;
        OwnershipToken = ownershipToken;
        ClaimedAtUtc = claimedAtUtc;
        ExpiresAtUtc = expiresAtUtc;
        Authorization = authorization;
        ExpectedSourceGeneration = expectedSourceGeneration;
        PayloadFingerprint = AnalysisJobOperationFingerprint.ClaimNext(
            claimTransitionId,
            spaceId,
            ownerId,
            ownershipToken,
            claimedAtUtc,
            expiresAtUtc,
            authorization,
            expectedSourceGeneration);
    }

    public Guid ClaimTransitionId { get; }

    public Guid SpaceId { get; }

    public Guid OwnerId { get; }

    public Guid OwnershipToken { get; }

    public DateTimeOffset ClaimedAtUtc { get; }

    public DateTimeOffset ExpiresAtUtc { get; }

    public AnalysisGrantValidationRequest Authorization { get; }

    public AnalysisGrantSourceGeneration ExpectedSourceGeneration { get; }

    public string PayloadFingerprint { get; }

    private static AnalysisContractException InvalidJob() =>
        new(AnalysisContractCode.InvalidJob);
}

public enum AnalysisLeaseRenewalStatus
{
    Renewed,
    Replayed,
    RevisionConflict,
    ClaimMismatch,
    LeaseExpired,
    Unauthorized,
    Unknown
}

public sealed record AnalysisLeaseRenewalResult(
    AnalysisLeaseRenewalStatus Status,
    AnalysisJobSnapshot? Snapshot,
    string? ReasonCode);

public sealed record AnalysisLeaseRenewalRequest
{
    public AnalysisLeaseRenewalRequest(
        Guid transitionId,
        Guid jobId,
        long expectedRevision,
        Guid ownerId,
        Guid ownershipToken,
        DateTimeOffset renewedAtUtc,
        DateTimeOffset expiresAtUtc,
        AnalysisGrantValidationRequest authorization,
        AnalysisGrantSourceGeneration expectedSourceGeneration)
    {
        if (transitionId == Guid.Empty
            || jobId == Guid.Empty
            || expectedRevision < 0
            || ownerId == Guid.Empty
            || ownershipToken == Guid.Empty
            || renewedAtUtc == default
            || expiresAtUtc <= renewedAtUtc
            || authorization is null
            || authorization.Target is null
            || expectedSourceGeneration is null
            || expectedSourceGeneration.SpaceId
                != authorization.Target.SpaceId)
        {
            throw InvalidJob();
        }
        TransitionId = transitionId;
        JobId = jobId;
        ExpectedRevision = expectedRevision;
        OwnerId = ownerId;
        OwnershipToken = ownershipToken;
        RenewedAtUtc = renewedAtUtc;
        ExpiresAtUtc = expiresAtUtc;
        Authorization = authorization;
        ExpectedSourceGeneration = expectedSourceGeneration;
        PayloadFingerprint = AnalysisJobOperationFingerprint.LeaseRenewal(
            transitionId,
            jobId,
            expectedRevision,
            ownerId,
            ownershipToken,
            renewedAtUtc,
            expiresAtUtc,
            authorization,
            expectedSourceGeneration);
    }

    public Guid TransitionId { get; }

    public Guid JobId { get; }

    public long ExpectedRevision { get; }

    public Guid OwnerId { get; }

    public Guid OwnershipToken { get; }

    public DateTimeOffset RenewedAtUtc { get; }

    public DateTimeOffset ExpiresAtUtc { get; }

    public AnalysisGrantValidationRequest Authorization { get; }

    public AnalysisGrantSourceGeneration ExpectedSourceGeneration { get; }

    public string PayloadFingerprint { get; }

    private static AnalysisContractException InvalidJob() =>
        new(AnalysisContractCode.InvalidJob);
}

/// <summary>
/// Intrinsic transition payload only. Operation-level idempotency must use the
/// corresponding full request PayloadFingerprint.
/// </summary>
public static class AnalysisJobTransitionFingerprint
{
    public const string SchemaIdentity = "tracefold.analysis.transition.v1";

    public static string Compute(AnalysisJobTransition transition)
    {
        ArgumentNullException.ThrowIfNull(transition);
        AnalysisJobClaim? claim = transition.NewClaim;
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "artifactId",
                    transition.ArtifactId is Guid artifactId
                        ? AnalysisCanonicalValue.FromString(
                            artifactId.ToString("N"))
                        : AnalysisCanonicalValue.Null),
                new(
                    "claimOwnerId",
                    transition.ClaimOwnerId is Guid claimOwnerId
                        ? AnalysisCanonicalValue.FromString(
                            claimOwnerId.ToString("N"))
                        : AnalysisCanonicalValue.Null),
                new(
                    "expectedRevision",
                    AnalysisCanonicalValue.FromInteger(
                        transition.ExpectedRevision)),
                new(
                    "jobId",
                    AnalysisCanonicalValue.FromString(
                        transition.JobId.ToString("N"))),
                new(
                    "kind",
                    AnalysisCanonicalValue.FromString(
                        transition.Kind.ToString())),
                new(
                    "newClaim",
                    claim is null
                        ? AnalysisCanonicalValue.Null
                        : AnalysisCanonicalValue.FromObject(
                        [
                            new(
                                "claimedAtUtcTicks",
                                AnalysisCanonicalValue.FromInteger(
                                    claim.ClaimedAtUtc.UtcTicks)),
                            new(
                                "expiresAtUtcTicks",
                                AnalysisCanonicalValue.FromInteger(
                                    claim.ExpiresAtUtc.UtcTicks)),
                            new(
                                "ownerId",
                                AnalysisCanonicalValue.FromString(
                                    claim.OwnerId.ToString("N"))),
                            new(
                                "ownershipToken",
                                AnalysisCanonicalValue.FromString(
                                    claim.OwnershipToken.ToString("N")))
                        ])),
                new(
                    "ownershipToken",
                    transition.OwnershipToken is Guid ownershipToken
                        ? AnalysisCanonicalValue.FromString(
                            ownershipToken.ToString("N"))
                        : AnalysisCanonicalValue.Null),
                new(
                    "reasonCode",
                    transition.ReasonCode is null
                        ? AnalysisCanonicalValue.Null
                        : AnalysisCanonicalValue.FromString(
                            transition.ReasonCode)),
                new(
                    "recordedAtUtcTicks",
                    AnalysisCanonicalValue.FromInteger(
                        transition.RecordedAtUtc.UtcTicks)),
                new(
                    "transitionId",
                    AnalysisCanonicalValue.FromString(
                        transition.TransitionId.ToString("N")))
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"{SchemaIdentity}\n{canonical}");
    }
}

public enum AnalysisJobTransitionStatus
{
    Applied,
    Replayed,
    DuplicateConflict,
    RevisionConflict,
    ClaimMismatch,
    InvalidTransition,
    Unauthorized,
    Unknown
}

public sealed record AnalysisJobTransitionResult(
    AnalysisJobTransitionStatus Status,
    AnalysisJobSnapshot? Snapshot,
    string? ReasonCode);

public sealed record AnalysisResumeRequest
{
    public AnalysisResumeRequest(
        AnalysisJobTransition transition,
        AnalysisGrantValidationRequest authorization,
        AnalysisGrantSourceGeneration expectedSourceGeneration)
    {
        if (transition is null
            || transition.Kind != AnalysisJobTransitionKind.Resume
            || transition.NewClaim is not null
            || authorization is null
            || authorization.Target is null
            || expectedSourceGeneration is null
            || expectedSourceGeneration.SpaceId
                != authorization.Target.SpaceId)
        {
            throw InvalidJob();
        }
        Transition = transition;
        Authorization = authorization;
        ExpectedSourceGeneration = expectedSourceGeneration;
        PayloadFingerprint = AnalysisJobOperationFingerprint.Resume(
            transition,
            authorization,
            expectedSourceGeneration);
    }

    public AnalysisJobTransition Transition { get; }

    public AnalysisGrantValidationRequest Authorization { get; }

    public AnalysisGrantSourceGeneration ExpectedSourceGeneration { get; }

    public string PayloadFingerprint { get; }

    private static AnalysisContractException InvalidJob() =>
        new(AnalysisContractCode.InvalidJob);
}

public sealed record AnalysisStartRequest
{
    public AnalysisStartRequest(
        AnalysisJobTransition transition,
        AnalysisGrantValidationRequest authorization,
        AnalysisGrantSourceGeneration expectedSourceGeneration)
    {
        if (transition is null
            || transition.Kind != AnalysisJobTransitionKind.Start
            || transition.NewClaim is not null
            || authorization is null
            || authorization.Target is null
            || expectedSourceGeneration is null
            || expectedSourceGeneration.SpaceId
                != authorization.Target.SpaceId)
        {
            throw InvalidJob();
        }
        Transition = transition;
        Authorization = authorization;
        ExpectedSourceGeneration = expectedSourceGeneration;
        PayloadFingerprint = AnalysisJobOperationFingerprint.Start(
            transition,
            authorization,
            expectedSourceGeneration);
    }

    public AnalysisJobTransition Transition { get; }

    public AnalysisGrantValidationRequest Authorization { get; }

    public AnalysisGrantSourceGeneration ExpectedSourceGeneration { get; }

    public string PayloadFingerprint { get; }

    private static AnalysisContractException InvalidJob() =>
        new(AnalysisContractCode.InvalidJob);
}

public enum AnalysisJobControlPurpose
{
    Cancel,
    Interrupt,
    Failure,
    ReconcileAfterRestart,
    MarkStale
}

public sealed record AnalysisJobControlAuthority
{
    public AnalysisJobControlAuthority(
        Guid authorityId,
        Guid spaceId,
        Guid jobId,
        AnalysisJobControlPurpose purpose,
        long authorityRevision,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset expiresAtUtc)
    {
        if (authorityId == Guid.Empty
            || spaceId == Guid.Empty
            || jobId == Guid.Empty
            || !Enum.IsDefined(purpose)
            || authorityRevision < 0
            || issuedAtUtc == default
            || expiresAtUtc <= issuedAtUtc)
        {
            throw InvalidJob();
        }
        AuthorityId = authorityId;
        SpaceId = spaceId;
        JobId = jobId;
        Purpose = purpose;
        AuthorityRevision = authorityRevision;
        IssuedAtUtc = issuedAtUtc;
        ExpiresAtUtc = expiresAtUtc;
    }

    public Guid AuthorityId { get; }

    public Guid SpaceId { get; }

    public Guid JobId { get; }

    public AnalysisJobControlPurpose Purpose { get; }

    public long AuthorityRevision { get; }

    public DateTimeOffset IssuedAtUtc { get; }

    public DateTimeOffset ExpiresAtUtc { get; }

    private static AnalysisContractException InvalidJob() =>
        new(AnalysisContractCode.InvalidJob);
}

public sealed record AnalysisJobControlRequest
{
    public AnalysisJobControlRequest(
        AnalysisJobTransition transition,
        AnalysisJobControlAuthority authority)
    {
        if (transition is null
            || authority is null
            || transition.JobId != authority.JobId
            || transition.RecordedAtUtc < authority.IssuedAtUtc
            || transition.RecordedAtUtc >= authority.ExpiresAtUtc
            || Purpose(transition.Kind) != authority.Purpose)
        {
            throw InvalidJob();
        }
        Transition = transition;
        Authority = authority;
        PayloadFingerprint = AnalysisJobOperationFingerprint.Control(
            transition,
            authority);
    }

    public AnalysisJobTransition Transition { get; }

    public AnalysisJobControlAuthority Authority { get; }

    public string PayloadFingerprint { get; }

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
            _ => throw InvalidJob()
        };

    private static AnalysisContractException InvalidJob() =>
        new(AnalysisContractCode.InvalidJob);
}

public enum AnalysisJobReadStatus
{
    Found,
    NotFound,
    Unknown
}

public sealed record AnalysisJobReadResult(
    AnalysisJobReadStatus Status,
    AnalysisJobSnapshot? Snapshot,
    string? ReasonCode);

public sealed record AnalysisInterruptedJobsResult(
    AnalysisJobReadStatus Status,
    IReadOnlyList<AnalysisJobSnapshot> Jobs,
    string? ReasonCode);

public sealed record AnalysisGrantPersistenceRecord
{
    public AnalysisGrantPersistenceRecord(
        AnalysisGrant grant,
        AnalysisGrantSourceGeneration sourceGeneration,
        DateTimeOffset createdAtUtc,
        DateTimeOffset? revokedAtUtc,
        Guid? revocationId)
    {
        bool invalidRevocation = revokedAtUtc is DateTimeOffset revokedAt
            && (revokedAt == default || revokedAt < createdAtUtc);
        if (grant is null
            || sourceGeneration is null
            || sourceGeneration.SpaceId != grant.Target.SpaceId
            || sourceGeneration.SourceRevision
                != grant.Source.SourceRevision
            || sourceGeneration.RevocationGeneration
                != grant.RevocationGeneration
            || createdAtUtc == default
            || createdAtUtc < grant.IssuedAtUtc
            || createdAtUtc >= grant.ExpiresAtUtc
            || revocationId == Guid.Empty
            || (revokedAtUtc is null) != (revocationId is null)
            || invalidRevocation)
        {
            throw InvalidGrant();
        }
        Grant = grant;
        SourceGeneration = sourceGeneration;
        CreatedAtUtc = createdAtUtc;
        RevokedAtUtc = revokedAtUtc;
        RevocationId = revocationId;
    }

    public AnalysisGrant Grant { get; }

    public AnalysisGrantSourceGeneration SourceGeneration { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public DateTimeOffset? RevokedAtUtc { get; }

    public Guid? RevocationId { get; }

    private static AnalysisContractException InvalidGrant() =>
        new(AnalysisContractCode.InvalidGrant);
}

public enum AnalysisGrantReadStatus
{
    Found,
    NotFound,
    Unknown
}

public sealed record AnalysisGrantReadResult(
    AnalysisGrantReadStatus Status,
    AnalysisGrantPersistenceRecord? Record,
    string? ReasonCode);

public enum AnalysisSourceGenerationReadStatus
{
    Found,
    NotFound,
    Unknown
}

public sealed record AnalysisSourceGenerationReadResult(
    AnalysisSourceGenerationReadStatus Status,
    AnalysisGrantSourceGeneration? Generation,
    string? ReasonCode);

public sealed record AnalysisGrantCreateRequest
{
    public AnalysisGrantCreateRequest(
        AnalysisGrant grant,
        AnalysisGrantSourceGeneration expectedSourceGeneration,
        DateTimeOffset createdAtUtc)
    {
        if (grant is null
            || expectedSourceGeneration is null
            || expectedSourceGeneration.SpaceId != grant.Target.SpaceId
            || expectedSourceGeneration.SourceRevision
                != grant.Source.SourceRevision
            || expectedSourceGeneration.RevocationGeneration
                != grant.RevocationGeneration
            || createdAtUtc == default
            || createdAtUtc < grant.IssuedAtUtc
            || createdAtUtc >= grant.ExpiresAtUtc)
        {
            throw InvalidGrant();
        }
        Grant = grant;
        ExpectedSourceGeneration = expectedSourceGeneration;
        CreatedAtUtc = createdAtUtc;
    }

    public AnalysisGrant Grant { get; }

    public AnalysisGrantSourceGeneration ExpectedSourceGeneration { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    private static AnalysisContractException InvalidGrant() =>
        new(AnalysisContractCode.InvalidGrant);
}

public enum AnalysisGrantCreateStatus
{
    Created,
    Idempotent,
    Conflict,
    SourceChanged,
    Unauthorized,
    Unknown
}

public sealed record AnalysisGrantCreateResult(
    AnalysisGrantCreateStatus Status,
    AnalysisGrantPersistenceRecord? Record,
    string? ReasonCode);

public sealed record AnalysisGrantRevokeRequest
{
    public AnalysisGrantRevokeRequest(
        Guid revocationId,
        Guid grantId,
        long expectedAuthorizationRevision,
        long expectedRevocationGeneration,
        long nextRevocationGeneration,
        DateTimeOffset revokedAtUtc)
    {
        if (revocationId == Guid.Empty
            || grantId == Guid.Empty
            || expectedAuthorizationRevision < 0
            || expectedRevocationGeneration < 0
            || expectedRevocationGeneration == long.MaxValue
            || nextRevocationGeneration != expectedRevocationGeneration + 1
            || revokedAtUtc == default)
        {
            throw InvalidGrant();
        }
        RevocationId = revocationId;
        GrantId = grantId;
        ExpectedAuthorizationRevision = expectedAuthorizationRevision;
        ExpectedRevocationGeneration = expectedRevocationGeneration;
        NextRevocationGeneration = nextRevocationGeneration;
        RevokedAtUtc = revokedAtUtc;
    }

    public Guid RevocationId { get; }

    public Guid GrantId { get; }

    public long ExpectedAuthorizationRevision { get; }

    public long ExpectedRevocationGeneration { get; }

    public long NextRevocationGeneration { get; }

    public DateTimeOffset RevokedAtUtc { get; }

    private static AnalysisContractException InvalidGrant() =>
        new(AnalysisContractCode.InvalidGrant);
}

public enum AnalysisGrantRevokeStatus
{
    Revoked,
    AlreadyRevoked,
    RevisionConflict,
    NotFound,
    Unauthorized,
    Unknown
}

public sealed record AnalysisGrantRevokeResult(
    AnalysisGrantRevokeStatus Status,
    AnalysisGrantPersistenceRecord? Record,
    string? ReasonCode);

public sealed record AnalysisArtifactPublicationKey
{
    private AnalysisArtifactPublicationKey(
        string intentFingerprint,
        int schemaVersion,
        string schemaKey,
        AnalysisArtifactKind kind,
        string payloadSha256,
        IReadOnlyList<Guid> parentArtifactIds,
        Guid? supersedesArtifactId)
    {
        Guid[] parents = parentArtifactIds.ToArray();
        if (!IsSha256(intentFingerprint)
            || schemaVersion <= 0
            || string.IsNullOrWhiteSpace(schemaKey)
            || !Enum.IsDefined(kind)
            || !IsSha256(payloadSha256)
            || parents.Any(id => id == Guid.Empty)
            || parents.Distinct().Count() != parents.Length
            || supersedesArtifactId == Guid.Empty)
        {
            throw InvalidArtifact();
        }
        IntentFingerprint = intentFingerprint;
        SchemaVersion = schemaVersion;
        SchemaKey = schemaKey;
        Kind = kind;
        PayloadSha256 = payloadSha256;
        ParentArtifactIds = Array.AsReadOnly(
            parents.OrderBy(id => id).ToArray());
        SupersedesArtifactId = supersedesArtifactId;
        Fingerprint = ComputeFingerprint();
    }

    public string IntentFingerprint { get; }

    public int SchemaVersion { get; }

    public string SchemaKey { get; }

    public AnalysisArtifactKind Kind { get; }

    public string PayloadSha256 { get; }

    public IReadOnlyList<Guid> ParentArtifactIds { get; }

    public Guid? SupersedesArtifactId { get; }

    public string Fingerprint { get; }

    public static AnalysisArtifactPublicationKey From(
        AnalysisArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        return new(
            AnalysisIntentCanonicalIdentity.ComputeFingerprint(
                artifact.Intent),
            artifact.SchemaVersion,
            artifact.SchemaKey,
            artifact.Kind,
            artifact.PayloadSha256,
            artifact.ParentArtifactIds,
            artifact.SupersedesArtifactId);
    }

    private string ComputeFingerprint()
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "intentFingerprint",
                    AnalysisCanonicalValue.FromString(IntentFingerprint)),
                new(
                    "kind",
                    AnalysisCanonicalValue.FromString(Kind.ToString())),
                new(
                    "parents",
                    AnalysisCanonicalValue.FromArray(
                        ParentArtifactIds.Select(
                            id => AnalysisCanonicalValue.FromString(
                                id.ToString("N"))))),
                new(
                    "payloadSha256",
                    AnalysisCanonicalValue.FromString(PayloadSha256)),
                new(
                    "schemaKey",
                    AnalysisCanonicalValue.FromString(SchemaKey)),
                new(
                    "schemaVersion",
                    AnalysisCanonicalValue.FromInteger(SchemaVersion)),
                new(
                    "supersedesArtifactId",
                    SupersedesArtifactId is Guid supersedes
                        ? AnalysisCanonicalValue.FromString(
                            supersedes.ToString("N"))
                        : AnalysisCanonicalValue.Null)
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.artifact-publication.v1\n{canonical}");
    }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static AnalysisContractException InvalidArtifact() =>
        new(AnalysisContractCode.InvalidArtifact);
}

public sealed record AnalysisArtifactPublicationRecord
{
    public AnalysisArtifactPublicationRecord(
        AnalysisArtifact artifact,
        string manualStateFingerprint,
        DateTimeOffset publishedAtUtc)
    {
        if (artifact is null
            || !IsSha256(manualStateFingerprint)
            || publishedAtUtc == default
            || publishedAtUtc < artifact.GeneratedAtUtc)
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidArtifact);
        }
        Artifact = artifact;
        Key = AnalysisArtifactPublicationKey.From(artifact);
        ManualStateFingerprint = manualStateFingerprint;
        PublishedAtUtc = publishedAtUtc;
        CreatorJobId = artifact.JobId;
    }

    public AnalysisArtifact Artifact { get; }

    public AnalysisArtifactPublicationKey Key { get; }

    public string ManualStateFingerprint { get; }

    public DateTimeOffset PublishedAtUtc { get; }

    public Guid CreatorJobId { get; }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

public static class AnalysisManualStateFingerprint
{
    public static string Compute(
        AnalysisManualScope scope,
        AnalysisManualHead? head)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (head is not null && head.Scope != scope)
            throw InvalidManual();
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "head",
                    head is null
                        ? AnalysisCanonicalValue.Null
                        : AnalysisCanonicalValue.FromObject(
                        [
                            new(
                                "revision",
                                AnalysisCanonicalValue.FromInteger(
                                    head.Revision)),
                            new(
                                "revisionId",
                                AnalysisCanonicalValue.FromString(
                                    head.RevisionId.ToString("N")))
                        ])),
                new(
                    "scope",
                    AnalysisCanonicalValue.FromObject(
                    [
                        new(
                            "assetId",
                            AnalysisCanonicalValue.FromString(
                                scope.AssetId.ToString("N"))),
                        new(
                            "kind",
                            AnalysisCanonicalValue.FromString(
                                scope.Kind.ToString())),
                        new(
                            "locator",
                            AnalysisIntentCanonicalIdentity.LocatorValue(
                                scope.Locator)),
                        new(
                            "spaceId",
                            AnalysisCanonicalValue.FromString(
                                scope.SpaceId.ToString("N")))
                    ]))
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.manual-state.v1\n{canonical}");
    }

    private static AnalysisContractException InvalidManual() =>
        new(AnalysisContractCode.InvalidManualRevision);
}

public sealed record AnalysisArtifactPublicationRequest
{
    public AnalysisArtifactPublicationRequest(
        AnalysisArtifact artifact,
        AnalysisJobTransition completeTransition,
        AnalysisGrantValidationRequest authorization,
        AnalysisGrantSourceGeneration expectedSourceGeneration,
        string expectedManualStateFingerprint)
    {
        if (artifact is null
            || completeTransition is null
            || completeTransition.TransitionId == Guid.Empty
            || completeTransition.Kind != AnalysisJobTransitionKind.Complete
            || completeTransition.JobId != artifact.JobId
            || completeTransition.ArtifactId is not null
            || completeTransition.NewClaim is not null
            || completeTransition.ClaimOwnerId is null
            || completeTransition.OwnershipToken is null
            || completeTransition.RecordedAtUtc == default
            || completeTransition.RecordedAtUtc < artifact.GeneratedAtUtc
            || authorization is null
            || authorization.Target is null
            || authorization.Locator != artifact.Intent.Locator
            || authorization.Capability
                != artifact.Intent.Processor.Capability
            || authorization.Target.SpaceId != artifact.Intent.SpaceId
            || authorization.Target.AssetId != artifact.Intent.AssetId
            || !artifact.Intent.MatchesCurrentInput(authorization.Target)
            || expectedSourceGeneration is null
            || expectedSourceGeneration.SpaceId != artifact.Intent.SpaceId
            || !IsSha256(expectedManualStateFingerprint))
        {
            throw InvalidArtifact();
        }
        Artifact = artifact;
        CompleteTransition = completeTransition;
        Authorization = authorization;
        ExpectedSourceGeneration = expectedSourceGeneration;
        ExpectedManualStateFingerprint = expectedManualStateFingerprint;
        PayloadFingerprint = AnalysisJobOperationFingerprint.Publication(
            artifact,
            completeTransition,
            authorization,
            expectedSourceGeneration,
            expectedManualStateFingerprint);
    }

    public AnalysisArtifact Artifact { get; }

    public AnalysisJobTransition CompleteTransition { get; }

    public Guid OperationId => CompleteTransition.TransitionId;

    public AnalysisGrantValidationRequest Authorization { get; }

    public AnalysisGrantSourceGeneration ExpectedSourceGeneration { get; }

    public string ExpectedManualStateFingerprint { get; }

    public string PayloadFingerprint { get; }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static AnalysisContractException InvalidArtifact() =>
        new(AnalysisContractCode.InvalidArtifact);
}

public enum AnalysisArtifactPublishStatus
{
    PublishedAndCompleted,
    Replayed,
    ExistingSameTuple,
    Conflict,
    Unauthorized,
    Unknown
}

public sealed record AnalysisArtifactPublishResult
{
    private AnalysisArtifactPublishResult(
        AnalysisArtifactPublishStatus status,
        AnalysisArtifactPublicationRecord? publication,
        AnalysisJobSnapshot? job,
        string? reasonCode)
    {
        Status = status;
        Publication = publication;
        Job = job;
        ReasonCode = reasonCode;
    }

    public AnalysisArtifactPublishStatus Status { get; }

    public AnalysisArtifactPublicationRecord? Publication { get; }

    public AnalysisJobSnapshot? Job { get; }

    public string? ReasonCode { get; }

    public static AnalysisArtifactPublishResult Completed(
        AnalysisArtifactPublishStatus status,
        AnalysisArtifactPublicationRecord publication,
        AnalysisJobSnapshot job)
    {
        if (status is not (
                AnalysisArtifactPublishStatus.PublishedAndCompleted
                or AnalysisArtifactPublishStatus.Replayed
                or AnalysisArtifactPublishStatus.ExistingSameTuple)
            || publication is null
            || job is null
            || job.Job.State != AnalysisJobState.Completed
            || job.Job.ArtifactId != publication.Artifact.ArtifactId
            || job.Job.Intent != publication.Artifact.Intent
            || status == AnalysisArtifactPublishStatus.PublishedAndCompleted
                && publication.CreatorJobId != job.Job.JobId)
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidArtifact);
        }
        return new(status, publication, job, reasonCode: null);
    }

    public static AnalysisArtifactPublishResult Failed(
        AnalysisArtifactPublishStatus status,
        string reasonCode)
    {
        if (status is not (
                AnalysisArtifactPublishStatus.Conflict
                or AnalysisArtifactPublishStatus.Unauthorized
                or AnalysisArtifactPublishStatus.Unknown)
            || string.IsNullOrWhiteSpace(reasonCode))
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidArtifact);
        }
        return new(
            status,
            publication: null,
            job: null,
            reasonCode);
    }
}

public sealed record AnalysisAuthorizedArtifactLookupRequest
{
    public AnalysisAuthorizedArtifactLookupRequest(
        AnalysisArtifactPublicationKey key,
        AnalysisGrantValidationRequest authorization,
        AnalysisGrantSourceGeneration expectedSourceGeneration,
        string expectedManualStateFingerprint)
    {
        if (key is null
            || authorization is null
            || authorization.Target is null
            || expectedSourceGeneration is null
            || expectedSourceGeneration.SpaceId != authorization.Target.SpaceId
            || !IsSha256(expectedManualStateFingerprint))
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidArtifact);
        }
        Key = key;
        Authorization = authorization;
        ExpectedSourceGeneration = expectedSourceGeneration;
        ExpectedManualStateFingerprint = expectedManualStateFingerprint;
    }

    public AnalysisArtifactPublicationKey Key { get; }

    public AnalysisGrantValidationRequest Authorization { get; }

    public AnalysisGrantSourceGeneration ExpectedSourceGeneration { get; }

    public string ExpectedManualStateFingerprint { get; }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

public sealed record AnalysisAuthorizedFreshArtifactRequest
{
    public AnalysisAuthorizedFreshArtifactRequest(
        Guid jobId,
        AnalysisArtifactKind kind,
        AnalysisGrantValidationRequest authorization,
        AnalysisGrantSourceGeneration expectedSourceGeneration,
        string expectedManualStateFingerprint)
    {
        if (jobId == Guid.Empty
            || !Enum.IsDefined(kind)
            || authorization is null
            || authorization.Target is null
            || expectedSourceGeneration is null
            || expectedSourceGeneration.SpaceId != authorization.Target.SpaceId
            || !IsSha256(expectedManualStateFingerprint))
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidArtifact);
        }
        JobId = jobId;
        Kind = kind;
        Authorization = authorization;
        ExpectedSourceGeneration = expectedSourceGeneration;
        ExpectedManualStateFingerprint = expectedManualStateFingerprint;
    }

    public Guid JobId { get; }

    public AnalysisArtifactKind Kind { get; }

    public AnalysisGrantValidationRequest Authorization { get; }

    public AnalysisGrantSourceGeneration ExpectedSourceGeneration { get; }

    public string ExpectedManualStateFingerprint { get; }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

public sealed record AnalysisAuthorizedIntentArtifactRequest
{
    public AnalysisAuthorizedIntentArtifactRequest(
        AnalysisIntentIdentity intent,
        AnalysisArtifactKind kind,
        AnalysisGrantValidationRequest authorization,
        AnalysisGrantSourceGeneration expectedSourceGeneration,
        string expectedManualStateFingerprint)
    {
        if (intent is null
            || !Enum.IsDefined(kind)
            || kind != OutputKind(intent.Processor.Capability)
            || authorization is null
            || authorization.Target is null
            || authorization.Capability != intent.Processor.Capability
            || authorization.Locator != intent.Locator
            || authorization.Target.SpaceId != intent.SpaceId
            || authorization.Target.AssetId != intent.AssetId
            || !intent.MatchesCurrentInput(authorization.Target)
            || expectedSourceGeneration is null
            || expectedSourceGeneration.SpaceId != intent.SpaceId
            || !IsSha256(expectedManualStateFingerprint))
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidArtifact);
        }
        Intent = intent;
        Kind = kind;
        Authorization = authorization;
        ExpectedSourceGeneration = expectedSourceGeneration;
        ExpectedManualStateFingerprint = expectedManualStateFingerprint;
    }

    public AnalysisIntentIdentity Intent { get; }

    public AnalysisArtifactKind Kind { get; }

    public AnalysisGrantValidationRequest Authorization { get; }

    public AnalysisGrantSourceGeneration ExpectedSourceGeneration { get; }

    public string ExpectedManualStateFingerprint { get; }

    private static AnalysisArtifactKind OutputKind(
        AnalysisCapability capability) =>
        capability switch
        {
            AnalysisCapability.MetadataRuleCandidates =>
                AnalysisArtifactKind.MetadataTagCandidates,
            AnalysisCapability.Ocr =>
                AnalysisArtifactKind.OcrText,
            AnalysisCapability.Transcription =>
                AnalysisArtifactKind.AudioTranscript,
            AnalysisCapability.FaceClustering =>
                AnalysisArtifactKind.FaceClusters,
            _ => throw new AnalysisContractException(
                AnalysisContractCode.InvalidArtifact)
        };

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

public sealed record AnalysisArtifactStateChangeRequest
{
    public AnalysisArtifactStateChangeRequest(
        Guid changeId,
        Guid artifactId,
        long expectedRevision,
        AnalysisArtifactState targetState,
        string reason,
        DateTimeOffset updatedAtUtc)
    {
        if (changeId == Guid.Empty
            || artifactId == Guid.Empty
            || expectedRevision <= 0
            || targetState is not (
                AnalysisArtifactState.Stale
                or AnalysisArtifactState.Invalidated)
            || string.IsNullOrWhiteSpace(reason)
            || updatedAtUtc == default)
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidArtifact);
        }
        ChangeId = changeId;
        ArtifactId = artifactId;
        ExpectedRevision = expectedRevision;
        TargetState = targetState;
        Reason = reason;
        UpdatedAtUtc = updatedAtUtc;
    }

    public Guid ChangeId { get; }

    public Guid ArtifactId { get; }

    public long ExpectedRevision { get; }

    public AnalysisArtifactState TargetState { get; }

    public string Reason { get; }

    public DateTimeOffset UpdatedAtUtc { get; }
}

public enum AnalysisArtifactStateChangeStatus
{
    Changed,
    Replayed,
    RevisionConflict,
    NotFound,
    InvalidTransition,
    Unknown
}

public sealed record AnalysisArtifactStateChangeResult(
    AnalysisArtifactStateChangeStatus Status,
    AnalysisArtifact? Artifact,
    string? ReasonCode);

public enum AnalysisArtifactAccessReadStatus
{
    Found,
    NotFound,
    Stale,
    Unauthorized,
    Unknown
}

public sealed record AnalysisArtifactReadResult(
    AnalysisArtifactAccessReadStatus Status,
    AnalysisArtifactPublicationRecord? Publication,
    string? ReasonCode);

public sealed record AnalysisArtifactsResult(
    AnalysisArtifactAccessReadStatus Status,
    IReadOnlyList<AnalysisArtifactPublicationRecord> Publications,
    string? ReasonCode);

public sealed record AnalysisManualHeadResult(
    AnalysisJobReadStatus Status,
    AnalysisManualHead? Head,
    string? ReasonCode);

public sealed record AnalysisManualAppendRequest
{
    public AnalysisManualAppendRequest(
        AnalysisManualRevision revision,
        long expectedHeadRevision,
        Guid? expectedHeadRevisionId)
    {
        bool headMatchesRevision = expectedHeadRevision == 0
            ? expectedHeadRevisionId is null
            : expectedHeadRevisionId.HasValue
                && expectedHeadRevisionId.Value != Guid.Empty;
        if (revision is null
            || expectedHeadRevision < 0
            || expectedHeadRevision == long.MaxValue
            || !headMatchesRevision
            || revision.Revision != expectedHeadRevision + 1)
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidManualRevision);
        }
        Revision = revision;
        ExpectedHeadRevision = expectedHeadRevision;
        ExpectedHeadRevisionId = expectedHeadRevisionId;
    }

    public AnalysisManualRevision Revision { get; }

    public long ExpectedHeadRevision { get; }

    public Guid? ExpectedHeadRevisionId { get; }
}

public enum AnalysisManualAppendStatus
{
    Appended,
    Idempotent,
    Conflict,
    Unknown
}

public sealed record AnalysisManualAppendResult(
    AnalysisManualAppendStatus Status,
    AnalysisManualRevision? Revision,
    AnalysisManualHead? CurrentHead,
    string? ReasonCode);

public interface IAnalysisGrantPersistenceStore
{
    /// <summary>
    /// A stored grant is historical evidence, not a live capability.
    /// </summary>
    Task<AnalysisGrantReadResult> FindAsync(
        Guid grantId,
        CancellationToken cancellationToken);

    Task<AnalysisSourceGenerationReadResult>
        ReadCurrentSourceGenerationAsync(
            Guid spaceId,
            CancellationToken cancellationToken);

    /// <summary>
    /// Same GrantId and full canonical grant returns the original record; a
    /// different grant with the same ID is a conflict.
    /// The implementation reads an already-initialized current generation in
    /// the same protected transaction. Missing or unknown generation state fails
    /// closed; creating a grant never initializes or advances generation state.
    /// </summary>
    Task<AnalysisGrantCreateResult> CreateAsync(
        AnalysisGrantCreateRequest request,
        CancellationToken cancellationToken);

    Task<AnalysisGrantRevokeResult> RevokeAsync(
        AnalysisGrantRevokeRequest request,
        CancellationToken cancellationToken);
}

public interface IAnalysisGenerationBoundaryVerifier
{
    /// <summary>
    /// Verifies that a live active-space event authorizes this exact initialize
    /// effect. The result must bind the complete request effect fingerprint.
    /// Missing, unavailable or indeterminate verification is Unknown; it never
    /// authorizes a write.
    /// </summary>
    Task<AnalysisGenerationBoundaryVerificationResult> VerifyInitializeAsync(
        AnalysisGenerationInitializeRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Verifies that a live restore-boundary event authorizes this exact
    /// expected-generation CAS effect. The result must bind the complete request
    /// effect fingerprint. Missing, unavailable or indeterminate verification is
    /// Unknown; it never authorizes a write.
    /// </summary>
    Task<AnalysisGenerationBoundaryVerificationResult> VerifyAdvanceAsync(
        AnalysisGenerationAdvanceRequest request,
        CancellationToken cancellationToken);
}

public interface IAnalysisGenerationControlStore
{
    /// <summary>
    /// Resolves one generation-control operation ID before any current-state
    /// interpretation. Unknown lookup outcome must not be converted to an empty
    /// result.
    /// </summary>
    Task<AnalysisGenerationOperationLookupResult> FindOperationAsync(
        Guid operationId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reads the current generation for a space. Known absence returns
    /// KnownAbsent; an indeterminate read must return Unknown.
    /// </summary>
    Task<AnalysisGenerationCurrentReadResult> ReadCurrentAsync(
        Guid spaceId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Resolves the operation ID first. A found operation replays the original
    /// record only when its full effect fingerprint matches, before live
    /// verification. For a new operation, the implementation must obtain a
    /// Verified result from IAnalysisGenerationBoundaryVerifier whose receipt
    /// effect fingerprint matches this request. A missing verifier, non-Verified
    /// result or fingerprint mismatch returns Unknown without a write. Only then
    /// does it check known absence and insert a non-zero restore generation in
    /// one protected transaction. Existing generation state is never
    /// overwritten.
    /// </summary>
    Task<AnalysisGenerationControlResult> InitializeIfAbsentAsync(
        AnalysisGenerationInitializeRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Resolves the operation ID first. A found operation replays the original
    /// record only when its full effect fingerprint matches, before live
    /// verification. For a new operation, the implementation must obtain a
    /// Verified result from IAnalysisGenerationBoundaryVerifier whose receipt
    /// effect fingerprint matches this request. A missing verifier, non-Verified
    /// result or fingerprint mismatch returns Unknown without a write. Only then
    /// does it read and compare the current generation inside one protected
    /// expected-generation CAS transaction. A missing current generation returns
    /// NotInitialized; an indeterminate read returns Unknown. Only one dimension
    /// may advance by exactly one. The live boundary verification and SQL CAS
    /// are separate mandatory checks; neither substitutes for the other.
    /// </summary>
    Task<AnalysisGenerationControlResult> AdvanceAsync(
        AnalysisGenerationAdvanceRequest request,
        CancellationToken cancellationToken);
}

public interface IAnalysisJobStore
{
    /// <remarks>
    /// Every operation carrying a transition ID must first resolve that ID. An
    /// identical full payload replays the original result; a different payload
    /// is a typed duplicate conflict and must never be accepted as a second
    /// success.
    /// </remarks>
    /// <summary>
    /// Reconstructs and validates a job snapshot, but does not grant execution
    /// authority.
    /// </summary>
    Task<AnalysisJobReadResult> FindAsync(
        Guid jobId,
        CancellationToken cancellationToken);

    Task<AnalysisJobReadResult> FindQueuedAsync(
        Guid jobId,
        CancellationToken cancellationToken);

    /// <summary>
    /// A repeated RequestId with both the same intrinsic payload fingerprint and
    /// the same authorized effect fingerprint returns the original
    /// acknowledgement. Different intrinsic content or grant/source/target
    /// binding is a typed conflict. Active coalescing requires the same
    /// authorized-effect binding and a current authorization check in the
    /// protected transaction; an acknowledgement never rebinds or resumes
    /// execution.
    /// </summary>
    Task<AnalysisJobRequestResult> AcceptRequestAsync(
        AnalysisAuthorizedJobRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Selects at most one authorized queued job and applies its claim in one
    /// transaction. The implementation validates the current grant and source
    /// generation before writing; an expired claim is never revived.
    /// </summary>
    Task<AnalysisClaimNextResult> ClaimNextAsync(
        AnalysisClaimNextRequest request,
        CancellationToken cancellationToken);

    Task<AnalysisLeaseRenewalResult> RenewClaimAsync(
        AnalysisLeaseRenewalRequest request,
        CancellationToken cancellationToken);

    Task<AnalysisJobTransitionResult> StartAsync(
        AnalysisStartRequest request,
        CancellationToken cancellationToken);

    Task<AnalysisJobTransitionResult> ResumeInterruptedAsync(
        AnalysisResumeRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Applies cancellation, interruption, failure, restart reconciliation or
    /// stale marking under a separately validated, scoped operation authority
    /// plus expected-revision/claim checks. Stop authority never reads content or
    /// publishes an artifact and remains available after content grant revocation.
    /// </summary>
    Task<AnalysisJobTransitionResult> ApplyControlTransitionAsync(
        AnalysisJobControlRequest request,
        CancellationToken cancellationToken);

    Task<AnalysisInterruptedJobsResult> ReadInterruptedAsync(
        Guid spaceId,
        CancellationToken cancellationToken);
}

public interface IAnalysisArtifactStore
{
    /// <summary>
    /// Raw lookup is historical evidence only. Content-bearing cache use must
    /// call FindPublishedAsync or ReadFreshAsync with current authorization.
    /// </summary>
    Task<AnalysisArtifactReadResult> FindAsync(
        Guid artifactId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Current-tuple cache lookup. The implementation must verify current grant,
    /// source/restore generation and both the requested and stored publication
    /// manual-state fingerprints inside the protected read boundary before
    /// returning a publication record.
    /// </summary>
    Task<AnalysisArtifactReadResult> FindPublishedAsync(
        AnalysisAuthorizedArtifactLookupRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Returns machine artifacts selected or created for a job. A reused
    /// cross-job tuple appears here even though the artifact row's creator JobId
    /// remains the original creator. This read does not authorize cache use.
    /// </summary>
    Task<AnalysisArtifactsResult> ReadByJobAsync(
        Guid jobId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Returns publication records for currently Fresh artifacts selected for the
    /// job and kind after verifying current authorization and manual state. Slot
    /// and lineage selection remains explicit; the store must not impose
    /// whole-intent uniqueness that would reject distinct lineage branches.
    /// </summary>
    Task<AnalysisArtifactsResult> ReadFreshAsync(
        AnalysisAuthorizedFreshArtifactRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Returns publication records for all Fresh lineage branches of the full
    /// intent and kind after verifying current authorization and manual state.
    /// The implementation must not assume there can be only one Fresh artifact
    /// for the intent.
    /// </summary>
    Task<AnalysisArtifactsResult> ReadFreshByIntentAsync(
        AnalysisAuthorizedIntentArtifactRequest request,
        CancellationToken cancellationToken);

    /// <summary>
    /// Inserts or idempotently reuses the publication tuple and applies the
    /// Complete transition in one protected transaction. The implementation must
    /// re-read current grant/source/restore/lifecycle and manual head facts in
    /// that transaction. It resolves either the candidate ArtifactId for a new
    /// row or an existing ArtifactId for the same tuple, then writes the durable
    /// Complete transition with that resolved ID and binds it as the job's
    /// selected artifact. Replay comparison uses the request's operation payload
    /// fingerprint, not the post-resolution transition payload. Independent
    /// successes are not an atomic publication. A repeated OperationId with the
    /// same full operation payload returns the original publication/job result;
    /// a different operation kind or effect is a typed conflict.
    /// </summary>
    Task<AnalysisArtifactPublishResult> PublishAndCompleteAsync(
        AnalysisArtifactPublicationRequest request,
        CancellationToken cancellationToken);

    Task<AnalysisArtifactStateChangeResult> ChangeStateAsync(
        AnalysisArtifactStateChangeRequest request,
        CancellationToken cancellationToken);
}

public interface IAnalysisManualRevisionStore
{
    Task<IReadOnlyList<AnalysisManualRevision>> ReadAsync(
        AnalysisManualScope scope,
        CancellationToken cancellationToken);

    Task<AnalysisManualHeadResult> ReadHeadAsync(
        AnalysisManualScope scope,
        CancellationToken cancellationToken);

    /// <summary>
    /// Duplicate revision IDs with the same canonical payload are idempotent;
    /// otherwise the expected head revision and revision ID are both required to
    /// match before append.
    /// </summary>
    Task<AnalysisManualAppendResult> AppendIfHeadAsync(
        AnalysisManualAppendRequest request,
        CancellationToken cancellationToken);
}

