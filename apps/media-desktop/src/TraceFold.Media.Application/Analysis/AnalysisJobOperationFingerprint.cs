using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

public static class AnalysisJobOperationFingerprint
{
    public static string ClaimNext(
        Guid claimTransitionId,
        Guid spaceId,
        Guid ownerId,
        Guid ownershipToken,
        DateTimeOffset claimedAtUtc,
        DateTimeOffset expiresAtUtc,
        AnalysisGrantValidationRequest authorization,
        AnalysisGrantSourceGeneration generation)
    {
        return Compute(
            "claim-next",
            [
                new(
                    "authorization",
                    AuthorizationValue(authorization)),
                new(
                    "claimTransitionId",
                    AnalysisCanonicalValue.FromString(
                        claimTransitionId.ToString("N"))),
                new(
                    "claimedAtUtcTicks",
                    AnalysisCanonicalValue.FromInteger(claimedAtUtc.UtcTicks)),
                new(
                    "expiresAtUtcTicks",
                    AnalysisCanonicalValue.FromInteger(expiresAtUtc.UtcTicks)),
                new(
                    "generation",
                    GenerationValue(generation)),
                new(
                    "ownerId",
                    AnalysisCanonicalValue.FromString(ownerId.ToString("N"))),
                new(
                    "ownershipToken",
                    AnalysisCanonicalValue.FromString(
                        ownershipToken.ToString("N"))),
                new(
                    "spaceId",
                    AnalysisCanonicalValue.FromString(spaceId.ToString("N")))
            ]);
    }

    public static string LeaseRenewal(
        Guid transitionId,
        Guid jobId,
        long expectedRevision,
        Guid ownerId,
        Guid ownershipToken,
        DateTimeOffset renewedAtUtc,
        DateTimeOffset expiresAtUtc,
        AnalysisGrantValidationRequest authorization,
        AnalysisGrantSourceGeneration generation)
    {
        return Compute(
            "renew-claim",
            [
                new(
                    "authorization",
                    AuthorizationValue(authorization)),
                new(
                    "expectedRevision",
                    AnalysisCanonicalValue.FromInteger(expectedRevision)),
                new(
                    "expiresAtUtcTicks",
                    AnalysisCanonicalValue.FromInteger(expiresAtUtc.UtcTicks)),
                new(
                    "generation",
                    GenerationValue(generation)),
                new(
                    "jobId",
                    AnalysisCanonicalValue.FromString(jobId.ToString("N"))),
                new(
                    "ownerId",
                    AnalysisCanonicalValue.FromString(ownerId.ToString("N"))),
                new(
                    "ownershipToken",
                    AnalysisCanonicalValue.FromString(
                        ownershipToken.ToString("N"))),
                new(
                    "renewedAtUtcTicks",
                    AnalysisCanonicalValue.FromInteger(renewedAtUtc.UtcTicks)),
                new(
                    "transitionId",
                    AnalysisCanonicalValue.FromString(
                        transitionId.ToString("N")))
            ]);
    }

    public static string Start(
        AnalysisJobTransition transition,
        AnalysisGrantValidationRequest authorization,
        AnalysisGrantSourceGeneration generation) =>
        AuthorizedTransition("start", transition, authorization, generation);

    public static string Resume(
        AnalysisJobTransition transition,
        AnalysisGrantValidationRequest authorization,
        AnalysisGrantSourceGeneration generation) =>
        AuthorizedTransition("resume", transition, authorization, generation);

    private static string AuthorizedTransition(
        string operation,
        AnalysisJobTransition transition,
        AnalysisGrantValidationRequest authorization,
        AnalysisGrantSourceGeneration generation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentNullException.ThrowIfNull(transition);
        return Compute(
            operation,
            [
                new(
                    "authorization",
                    AuthorizationValue(authorization)),
                new(
                    "generation",
                    GenerationValue(generation)),
                new(
                    "transitionFingerprint",
                    AnalysisCanonicalValue.FromString(
                        AnalysisJobTransitionFingerprint.Compute(transition)))
            ]);
    }

    public static string Control(
        AnalysisJobTransition transition,
        AnalysisJobControlAuthority authority)
    {
        ArgumentNullException.ThrowIfNull(transition);
        ArgumentNullException.ThrowIfNull(authority);
        return Compute(
            "control",
            [
                new(
                    "authorityExpiresAtUtcTicks",
                    AnalysisCanonicalValue.FromInteger(
                        authority.ExpiresAtUtc.UtcTicks)),
                new(
                    "authorityId",
                    AnalysisCanonicalValue.FromString(
                        authority.AuthorityId.ToString("N"))),
                new(
                    "authorityIssuedAtUtcTicks",
                    AnalysisCanonicalValue.FromInteger(
                        authority.IssuedAtUtc.UtcTicks)),
                new(
                    "authorityRevision",
                    AnalysisCanonicalValue.FromInteger(
                        authority.AuthorityRevision)),
                new(
                    "jobId",
                    AnalysisCanonicalValue.FromString(
                        authority.JobId.ToString("N"))),
                new(
                    "purpose",
                    AnalysisCanonicalValue.FromString(
                        authority.Purpose.ToString())),
                new(
                    "spaceId",
                    AnalysisCanonicalValue.FromString(
                        authority.SpaceId.ToString("N"))),
                new(
                    "transitionFingerprint",
                    AnalysisCanonicalValue.FromString(
                        AnalysisJobTransitionFingerprint.Compute(transition)))
            ]);
    }

    public static string Publication(
        AnalysisArtifact artifact,
        AnalysisJobTransition completeTransition,
        AnalysisGrantValidationRequest authorization,
        AnalysisGrantSourceGeneration generation,
        string expectedManualStateFingerprint)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(completeTransition);
        return Compute(
            "publish-and-complete",
            [
                new(
                    "authorization",
                    AuthorizationValue(authorization)),
                new(
                    "generation",
                    GenerationValue(generation)),
                new(
                    "manualStateFingerprint",
                    AnalysisCanonicalValue.FromString(
                        expectedManualStateFingerprint)),
                new(
                    "publicationKey",
                    AnalysisCanonicalValue.FromString(
                        AnalysisArtifactPublicationKey.From(artifact)
                            .Fingerprint)),
                new(
                    "transitionFingerprint",
                    AnalysisCanonicalValue.FromString(
                        AnalysisJobTransitionFingerprint.Compute(
                            completeTransition)))
            ]);
    }

    private static AnalysisCanonicalValue AuthorizationValue(
        AnalysisGrantValidationRequest authorization)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        return AnalysisCanonicalValue.FromObject(
        [
            new(
                "capability",
                AnalysisCanonicalValue.FromString(
                    authorization.Capability.ToString())),
            new(
                "grantId",
                AnalysisCanonicalValue.FromString(
                    authorization.GrantId.ToString("N"))),
            new(
                "locator",
                AnalysisIntentCanonicalIdentity.LocatorValue(
                    authorization.Locator)),
            new(
                "target",
                TargetValue(authorization.Target))
        ]);
    }

    private static AnalysisCanonicalValue TargetValue(
        AnalysisTargetIdentity target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return AnalysisCanonicalValue.FromObject(
        [
            new(
                "assetId",
                AnalysisCanonicalValue.FromString(
                    target.AssetId.ToString("N"))),
            new(
                "lifecycleVersion",
                AnalysisCanonicalValue.FromInteger(
                    target.LifecycleVersion)),
            new(
                "metadataVersion",
                AnalysisCanonicalValue.FromInteger(
                    target.MetadataVersion)),
            new(
                "pageOrderVersion",
                target.PageOrderVersion is long pageOrder
                    ? AnalysisCanonicalValue.FromInteger(pageOrder)
                    : AnalysisCanonicalValue.Null),
            new(
                "sourceSha256",
                AnalysisCanonicalValue.FromString(target.SourceSha256)),
            new(
                "spaceId",
                AnalysisCanonicalValue.FromString(
                    target.SpaceId.ToString("N")))
        ]);
    }

    private static AnalysisCanonicalValue GenerationValue(
        AnalysisGrantSourceGeneration generation)
    {
        ArgumentNullException.ThrowIfNull(generation);
        return AnalysisCanonicalValue.FromObject(
        [
            new(
                "restoreGeneration",
                AnalysisCanonicalValue.FromInteger(
                    generation.RestoreGeneration)),
            new(
                "revocationGeneration",
                AnalysisCanonicalValue.FromInteger(
                    generation.RevocationGeneration)),
            new(
                "sourceRevision",
                AnalysisCanonicalValue.FromInteger(
                    generation.SourceRevision)),
            new(
                "spaceId",
                AnalysisCanonicalValue.FromString(
                    generation.SpaceId.ToString("N")))
        ]);
    }

    private static string Compute(
        string operation,
        IEnumerable<KeyValuePair<string, AnalysisCanonicalValue>> fields)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(fields));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.operation-payload.v1/{operation}\n{canonical}");
    }
}
