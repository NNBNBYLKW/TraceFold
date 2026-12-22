using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

public enum AnalysisRequestMode
{
    NewRequestOnly,
    CoalesceActive
}

public sealed record AnalysisJobRequest
{
    private AnalysisJobRequest(
        Guid requestId,
        AnalysisIntentIdentity intent,
        string intentFingerprint,
        string payloadFingerprint,
        AnalysisRequestMode mode,
        Guid? retryOfJobId,
        DateTimeOffset requestedAtUtc)
    {
        RequestId = requestId;
        Intent = intent;
        IntentFingerprint = intentFingerprint;
        PayloadFingerprint = payloadFingerprint;
        Mode = mode;
        RetryOfJobId = retryOfJobId;
        RequestedAtUtc = requestedAtUtc;
    }

    public Guid RequestId { get; }

    public AnalysisIntentIdentity Intent { get; }

    public string IntentFingerprint { get; }

    public string PayloadFingerprint { get; }

    public AnalysisRequestMode Mode { get; }

    public Guid? RetryOfJobId { get; }

    public DateTimeOffset RequestedAtUtc { get; }

    public static AnalysisJobRequest Create(
        Guid requestId,
        AnalysisIntentIdentity intent,
        AnalysisRequestMode mode,
        Guid? retryOfJobId,
        DateTimeOffset requestedAtUtc)
    {
        if (requestId == Guid.Empty
            || intent is null
            || !Enum.IsDefined(mode)
            || retryOfJobId == Guid.Empty
            || (mode == AnalysisRequestMode.CoalesceActive
                && retryOfJobId is not null)
            || requestedAtUtc == default)
        {
            throw InvalidJob();
        }
        string intentFingerprint =
            AnalysisIntentCanonicalIdentity.ComputeFingerprint(intent);
        return new(
            requestId,
            intent,
            intentFingerprint,
            ComputePayloadFingerprint(
                intentFingerprint,
                mode,
                retryOfJobId),
            mode,
            retryOfJobId,
            requestedAtUtc);
    }

    public static AnalysisJobRequest Restore(
        Guid requestId,
        AnalysisIntentIdentity intent,
        string storedIntentFingerprint,
        string storedPayloadFingerprint,
        AnalysisRequestMode mode,
        Guid? retryOfJobId,
        DateTimeOffset requestedAtUtc)
    {
        AnalysisJobRequest request = Create(
            requestId,
            intent,
            mode,
            retryOfJobId,
            requestedAtUtc);
        if (!string.Equals(
                request.IntentFingerprint,
                storedIntentFingerprint,
                StringComparison.Ordinal)
            || !string.Equals(
                request.PayloadFingerprint,
                storedPayloadFingerprint,
                StringComparison.Ordinal))
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidJob,
                "Stored request fingerprints do not match its payload.");
        }
        return request;
    }

    private static string ComputePayloadFingerprint(
        string intentFingerprint,
        AnalysisRequestMode mode,
        Guid? retryOfJobId)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "coalescing",
                    AnalysisCanonicalValue.FromString(mode.ToString())),
                new(
                    "intentFingerprint",
                    AnalysisCanonicalValue.FromString(intentFingerprint)),
                new(
                    "retryOfJobId",
                    retryOfJobId is Guid retry
                        ? AnalysisCanonicalValue.FromString(
                            retry.ToString("N"))
                        : AnalysisCanonicalValue.Null)
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.request.v1\n{canonical}");
    }

    private static AnalysisContractException InvalidJob() =>
        new(AnalysisContractCode.InvalidJob);
}

public sealed record AnalysisAuthorizationBinding
{
    public AnalysisAuthorizationBinding(
        Guid grantId,
        AnalysisTargetIdentity target,
        AnalysisGrantSourceGeneration generation)
    {
        if (grantId == Guid.Empty
            || target is null
            || generation is null
            || target.SpaceId != generation.SpaceId)
            throw InvalidJob();
        GrantId = grantId;
        Target = target;
        Generation = generation;
    }

    public Guid GrantId { get; }

    public AnalysisTargetIdentity Target { get; }

    public AnalysisGrantSourceGeneration Generation { get; }

    private static AnalysisContractException InvalidJob() =>
        new(AnalysisContractCode.InvalidJob);
}

public static class AnalysisAuthorizedEffectFingerprint
{
    public const string SchemaIdentity = "tracefold.analysis.authorized-effect.v1";

    public static string Compute(
        AnalysisJobRequest request,
        AnalysisAuthorizationBinding authorization)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(authorization);
        AnalysisTargetIdentity target = authorization.Target;
        AnalysisGrantSourceGeneration generation = authorization.Generation;
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "assetId",
                    AnalysisCanonicalValue.FromString(
                        target.AssetId.ToString("N"))),
                new(
                    "capability",
                    AnalysisCanonicalValue.FromString(
                        request.Intent.Processor.Capability.ToString())),
                new(
                    "grantId",
                    AnalysisCanonicalValue.FromString(
                        authorization.GrantId.ToString("N"))),
                new(
                    "lifecycleVersion",
                    AnalysisCanonicalValue.FromInteger(
                        target.LifecycleVersion)),
                new(
                    "locator",
                    AnalysisIntentCanonicalIdentity.LocatorValue(
                        request.Intent.Locator)),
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
                    "requestFingerprint",
                    AnalysisCanonicalValue.FromString(
                        request.PayloadFingerprint)),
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
                    "sourceSha256",
                    AnalysisCanonicalValue.FromString(
                        target.SourceSha256)),
                new(
                    "spaceId",
                    AnalysisCanonicalValue.FromString(
                        target.SpaceId.ToString("N")))
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"{SchemaIdentity}\n{canonical}");
    }
}

public sealed record AnalysisJobSnapshot
{
    public AnalysisJobSnapshot(
        AnalysisJobRequest request,
        AnalysisJob job,
        AnalysisAuthorizationBinding authorization,
        string authorizedEffectFingerprint)
    {
        if (request is null
            || job is null
            || authorization is null
            || job.Intent != request.Intent
            || job.CreatedAtUtc < request.RequestedAtUtc
            || request.RetryOfJobId == job.JobId
            || authorization.Generation.SpaceId != request.Intent.SpaceId
            || !request.Intent.MatchesCurrentInput(authorization.Target)
            || !string.Equals(
                authorizedEffectFingerprint,
                AnalysisAuthorizedEffectFingerprint.Compute(
                    request,
                    authorization),
                StringComparison.Ordinal))
        {
            throw InvalidJob();
        }
        Request = request;
        Job = job;
        Authorization = authorization;
        AuthorizedEffectFingerprint = authorizedEffectFingerprint;
    }

    public AnalysisJobRequest Request { get; }

    public AnalysisJob Job { get; }

    public AnalysisAuthorizationBinding Authorization { get; }

    public string AuthorizedEffectFingerprint { get; }

    private static AnalysisContractException InvalidJob() =>
        new(AnalysisContractCode.InvalidJob);
}

public sealed record AnalysisAuthorizedJobRequest
{
    public AnalysisAuthorizedJobRequest(
        AnalysisJobRequest request,
        AnalysisGrantValidationRequest authorization,
        AnalysisGrantSourceGeneration expectedSourceGeneration)
    {
        if (request is null
            || authorization is null
            || expectedSourceGeneration is null
            || authorization.Target is null
            || authorization.Locator is null
            || authorization.Target.SpaceId != request.Intent.SpaceId
            || authorization.Target.AssetId != request.Intent.AssetId
            || authorization.Locator != request.Intent.Locator
            || authorization.Capability
                != request.Intent.Processor.Capability
            || !request.Intent.MatchesCurrentInput(authorization.Target)
            || expectedSourceGeneration.SpaceId != request.Intent.SpaceId)
        {
            throw InvalidJob();
        }
        Request = request;
        Authorization = authorization;
        ExpectedSourceGeneration = expectedSourceGeneration;
        Binding = new(
            authorization.GrantId,
            authorization.Target,
            expectedSourceGeneration);
        EffectFingerprint = AnalysisAuthorizedEffectFingerprint.Compute(
            request,
            Binding);
    }

    public AnalysisJobRequest Request { get; }

    public AnalysisGrantValidationRequest Authorization { get; }

    public AnalysisGrantSourceGeneration ExpectedSourceGeneration { get; }

    public AnalysisAuthorizationBinding Binding { get; }

    /// <summary>
    /// Stable authorization-effect identity. Evaluation time is deliberately
    /// excluded so a re-observation of the same grant/generation is idempotent,
    /// while grant, target, locator, capability or generation changes conflict.
    /// </summary>
    public string EffectFingerprint { get; }

    private static AnalysisContractException InvalidJob() =>
        new(AnalysisContractCode.InvalidJob);
}
