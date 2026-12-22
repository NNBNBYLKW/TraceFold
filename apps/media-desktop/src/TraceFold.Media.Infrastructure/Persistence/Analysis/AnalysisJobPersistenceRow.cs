using System.Globalization;
using System.Text.Json.Serialization;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed class AnalysisJobPersistenceRow
{
    [JsonRequired]
    public int SchemaVersion { get; set; } =
        AnalysisPersistenceRowCodec.CurrentSchemaVersion;

    public Guid JobId { get; set; }

    public Guid RequestId { get; set; }

    public Guid IntentSpaceId { get; set; }

    public Guid IntentAssetId { get; set; }

    public required string IntentSourceSha256 { get; set; }

    public long IntentMetadataVersion { get; set; }

    public long? IntentPageOrderVersion { get; set; }

    public long IntentLifecycleVersion { get; set; }

    public required string ProcessorKey { get; set; }

    public required string ProcessorVersion { get; set; }

    public AnalysisCapability Capability { get; set; }

    public AnalysisInputDependency InputDependencies { get; set; }

    public string? ModelKey { get; set; }

    public string? ModelVersion { get; set; }

    public AnalysisLocatorKind IntentLocatorKind { get; set; }

    public required string IntentLocatorData { get; set; }

    public required string ParameterFingerprint { get; set; }

    public required string IntentFingerprint { get; set; }

    public AnalysisRequestMode RequestMode { get; set; }

    public Guid? RetryOfJobId { get; set; }

    public required string RequestPayloadFingerprint { get; set; }

    public DateTimeOffset RequestedAtUtc { get; set; }

    public AnalysisJobState JobState { get; set; }

    public long JobRevision { get; set; }

    public int Attempt { get; set; }

    public Guid? ClaimOwnerId { get; set; }

    public Guid? ClaimOwnershipToken { get; set; }

    public DateTimeOffset? ClaimClaimedAtUtc { get; set; }

    public DateTimeOffset? ClaimExpiresAtUtc { get; set; }

    public Guid? SelectedArtifactId { get; set; }

    public string? ReasonCode { get; set; }

    public DateTimeOffset JobCreatedAtUtc { get; set; }

    public DateTimeOffset JobUpdatedAtUtc { get; set; }

    public Guid AuthorizationGrantId { get; set; }

    public Guid AuthorizationSpaceId { get; set; }

    public Guid AuthorizationAssetId { get; set; }

    public required string AuthorizationSourceSha256 { get; set; }

    public long AuthorizationMetadataVersion { get; set; }

    public long? AuthorizationPageOrderVersion { get; set; }

    public long AuthorizationLifecycleVersion { get; set; }

    public long AuthorizationSourceRevision { get; set; }

    public long AuthorizationRestoreGeneration { get; set; }

    public long AuthorizationRevocationGeneration { get; set; }

    public required string AuthorizedEffectFingerprint { get; set; }

    public required string SnapshotSha256 { get; set; }
}

internal static class AnalysisJobPersistenceRowCodec
{
    public static AnalysisJobPersistenceRow Encode(
        AnalysisJobSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        LocatorColumns locator =
            AnalysisPersistenceRowCodec.EncodeLocator(
                snapshot.Request.Intent.Locator);
        AnalysisTargetIdentity authorizationTarget =
            snapshot.Authorization.Target;
        DateTimeOffset requestedAtUtc =
            AnalysisPersistenceRowCodec.RequireUtc(
                snapshot.Request.RequestedAtUtc,
                "job.RequestedAtUtc");
        DateTimeOffset createdAtUtc =
            AnalysisPersistenceRowCodec.RequireUtc(
                snapshot.Job.CreatedAtUtc,
                "job.CreatedAtUtc");
        DateTimeOffset updatedAtUtc =
            AnalysisPersistenceRowCodec.RequireUtc(
                snapshot.Job.UpdatedAtUtc,
                "job.UpdatedAtUtc");
        DateTimeOffset? claimClaimedAtUtc =
            AnalysisPersistenceRowCodec.RequireOptionalUtc(
                snapshot.Job.Claim?.ClaimedAtUtc,
                "job.ClaimClaimedAtUtc");
        DateTimeOffset? claimExpiresAtUtc =
            AnalysisPersistenceRowCodec.RequireOptionalUtc(
                snapshot.Job.Claim?.ExpiresAtUtc,
                "job.ClaimExpiresAtUtc");
        return new AnalysisJobPersistenceRow
        {
            JobId = snapshot.Job.JobId,
            RequestId = snapshot.Request.RequestId,
            IntentSpaceId = snapshot.Request.Intent.SpaceId,
            IntentAssetId = snapshot.Request.Intent.AssetId,
            IntentSourceSha256 =
                snapshot.Request.Intent.InputVersions.SourceSha256,
            IntentMetadataVersion =
                snapshot.Authorization.Target.MetadataVersion,
            IntentPageOrderVersion =
                snapshot.Authorization.Target.PageOrderVersion,
            IntentLifecycleVersion =
                snapshot.Authorization.Target.LifecycleVersion,
            ProcessorKey =
                snapshot.Request.Intent.Processor.ProcessorKey,
            ProcessorVersion =
                snapshot.Request.Intent.Processor.ProcessorVersion,
            Capability =
                snapshot.Request.Intent.Processor.Capability,
            InputDependencies =
                snapshot.Request.Intent.Processor.InputDependencies,
            ModelKey =
                snapshot.Request.Intent.Processor.ModelKey,
            ModelVersion =
                snapshot.Request.Intent.Processor.ModelVersion,
            IntentLocatorKind = locator.Kind,
            IntentLocatorData = locator.Data,
            ParameterFingerprint =
                snapshot.Request.Intent.ParameterFingerprint,
            IntentFingerprint = snapshot.Request.IntentFingerprint,
            RequestMode = snapshot.Request.Mode,
            RetryOfJobId = snapshot.Request.RetryOfJobId,
            RequestPayloadFingerprint =
                snapshot.Request.PayloadFingerprint,
            RequestedAtUtc = requestedAtUtc,
            JobState = snapshot.Job.State,
            JobRevision = snapshot.Job.Revision,
            Attempt = snapshot.Job.Attempt,
            ClaimOwnerId = snapshot.Job.Claim?.OwnerId,
            ClaimOwnershipToken =
                snapshot.Job.Claim?.OwnershipToken,
            ClaimClaimedAtUtc = claimClaimedAtUtc,
            ClaimExpiresAtUtc = claimExpiresAtUtc,
            SelectedArtifactId = snapshot.Job.ArtifactId,
            ReasonCode = snapshot.Job.ReasonCode,
            JobCreatedAtUtc = createdAtUtc,
            JobUpdatedAtUtc = updatedAtUtc,
            AuthorizationGrantId =
                snapshot.Authorization.GrantId,
            AuthorizationSpaceId = authorizationTarget.SpaceId,
            AuthorizationAssetId = authorizationTarget.AssetId,
            AuthorizationSourceSha256 =
                authorizationTarget.SourceSha256,
            AuthorizationMetadataVersion =
                authorizationTarget.MetadataVersion,
            AuthorizationPageOrderVersion =
                authorizationTarget.PageOrderVersion,
            AuthorizationLifecycleVersion =
                authorizationTarget.LifecycleVersion,
            AuthorizationSourceRevision =
                snapshot.Authorization.Generation.SourceRevision,
            AuthorizationRestoreGeneration =
                snapshot.Authorization.Generation.RestoreGeneration,
            AuthorizationRevocationGeneration =
                snapshot.Authorization.Generation.RevocationGeneration,
            AuthorizedEffectFingerprint =
                snapshot.AuthorizedEffectFingerprint,
            SnapshotSha256 = ComputeSnapshotSha256(snapshot)
        };
    }

    public static AnalysisJobSnapshot Decode(
        AnalysisJobPersistenceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        AnalysisPersistenceRowCodec.RequireSchema(row.SchemaVersion);
        string snapshotSha256 =
            AnalysisPersistenceRowCodec.RequireSha256(
                row.SnapshotSha256,
                "job.SnapshotSha256");
        AnalysisTargetIdentity intentTarget =
            AnalysisTargetIdentity.Create(
                AnalysisPersistenceRowCodec.RequireGuid(
                    row.IntentSpaceId,
                    "job.IntentSpaceId"),
                AnalysisPersistenceRowCodec.RequireGuid(
                    row.IntentAssetId,
                    "job.IntentAssetId"),
                AnalysisPersistenceRowCodec.RequireSha256(
                    row.IntentSourceSha256,
                    "job.IntentSourceSha256"),
                row.IntentMetadataVersion,
                row.IntentPageOrderVersion,
                row.IntentLifecycleVersion);
        var processor = AnalysisProcessorIdentity.Create(
            row.ProcessorKey,
            row.ProcessorVersion,
            row.Capability,
            row.InputDependencies,
            row.ModelKey,
            row.ModelVersion);
        AnalysisIntentIdentity intent = AnalysisIntentIdentity.Create(
            intentTarget,
            processor,
            AnalysisPersistenceRowCodec.DecodeLocator(
                row.IntentLocatorKind,
                row.IntentLocatorData),
            AnalysisPersistenceRowCodec.RequireSha256(
                row.ParameterFingerprint,
                "job.ParameterFingerprint"));
        string expectedIntentFingerprint =
            AnalysisPersistenceRowCodec.RequireSha256(
                row.IntentFingerprint,
                "job.IntentFingerprint");
        if (!string.Equals(
                AnalysisIntentCanonicalIdentity.ComputeFingerprint(intent),
                expectedIntentFingerprint,
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                "Stored intent fingerprint does not match its payload.");
        }
        AnalysisJobRequest request = AnalysisJobRequest.Restore(
            AnalysisPersistenceRowCodec.RequireGuid(
                row.RequestId,
                "job.RequestId"),
            intent,
            expectedIntentFingerprint,
            AnalysisPersistenceRowCodec.RequireSha256(
                row.RequestPayloadFingerprint,
                "job.RequestPayloadFingerprint"),
            row.RequestMode,
            AnalysisPersistenceRowCodec.RequireOptionalGuid(
                row.RetryOfJobId,
                "job.RetryOfJobId"),
            AnalysisPersistenceRowCodec.RequireUtc(
                row.RequestedAtUtc,
                "job.RequestedAtUtc"));
        AnalysisJobClaim? claim = DecodeClaim(row);
        AnalysisJob job = AnalysisJob.Restore(
            AnalysisPersistenceRowCodec.RequireGuid(
                row.JobId,
                "job.JobId"),
            intent,
            row.JobState,
            row.JobRevision,
            row.Attempt,
            claim,
            AnalysisPersistenceRowCodec.RequireOptionalGuid(
                row.SelectedArtifactId,
                "job.SelectedArtifactId"),
            row.ReasonCode,
            AnalysisPersistenceRowCodec.RequireUtc(
                row.JobCreatedAtUtc,
                "job.CreatedAtUtc"),
            AnalysisPersistenceRowCodec.RequireUtc(
                row.JobUpdatedAtUtc,
                "job.UpdatedAtUtc"));
        AnalysisTargetIdentity authorizationTarget =
            AnalysisTargetIdentity.Create(
                AnalysisPersistenceRowCodec.RequireGuid(
                    row.AuthorizationSpaceId,
                    "job.AuthorizationSpaceId"),
                AnalysisPersistenceRowCodec.RequireGuid(
                    row.AuthorizationAssetId,
                    "job.AuthorizationAssetId"),
                AnalysisPersistenceRowCodec.RequireSha256(
                    row.AuthorizationSourceSha256,
                    "job.AuthorizationSourceSha256"),
                row.AuthorizationMetadataVersion,
                row.AuthorizationPageOrderVersion,
                row.AuthorizationLifecycleVersion);
        var generation = new AnalysisGrantSourceGeneration(
            authorizationTarget.SpaceId,
            row.AuthorizationSourceRevision,
            row.AuthorizationRestoreGeneration,
            row.AuthorizationRevocationGeneration);
        var authorization = new AnalysisAuthorizationBinding(
            AnalysisPersistenceRowCodec.RequireGuid(
                row.AuthorizationGrantId,
                "job.AuthorizationGrantId"),
            authorizationTarget,
            generation);
        var snapshot = new AnalysisJobSnapshot(
            request,
            job,
            authorization,
            AnalysisPersistenceRowCodec.RequireSha256(
                row.AuthorizedEffectFingerprint,
                "job.AuthorizedEffectFingerprint"));
        if (!string.Equals(
                snapshotSha256,
                ComputeSnapshotSha256(snapshot),
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                "Stored job snapshot hash does not match its payload.");
        }
        return snapshot;
    }

    private static AnalysisJobClaim? DecodeClaim(
        AnalysisJobPersistenceRow row)
    {
        object?[] values =
        [
            row.ClaimOwnerId,
            row.ClaimOwnershipToken,
            row.ClaimClaimedAtUtc,
            row.ClaimExpiresAtUtc
        ];
        int present = values.Count(value => value is not null);
        if (present == 0)
            return null;
        if (present != values.Length)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Stored claim columns are only partially populated.");
        }
        return new AnalysisJobClaim(
            AnalysisPersistenceRowCodec.RequireRequiredGuid(
                row.ClaimOwnerId,
                "job.ClaimOwnerId"),
            AnalysisPersistenceRowCodec.RequireRequiredGuid(
                row.ClaimOwnershipToken,
                "job.ClaimOwnershipToken"),
            AnalysisPersistenceRowCodec.RequireRequiredUtc(
                row.ClaimClaimedAtUtc,
                "job.ClaimClaimedAtUtc"),
            AnalysisPersistenceRowCodec.RequireRequiredUtc(
                row.ClaimExpiresAtUtc,
                "job.ClaimExpiresAtUtc"));
    }

    private static string ComputeSnapshotSha256(
        AnalysisJobSnapshot snapshot)
    {
        AnalysisJobRequest request = snapshot.Request;
        AnalysisJob job = snapshot.Job;
        AnalysisTargetIdentity authorization = snapshot.Authorization.Target;
        string requestLocation = string.Join(
            '|',
            request.Intent.Locator.Kind,
            AnalysisPersistenceRowCodec.EncodeLocator(
                request.Intent.Locator).Data);
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                Text("attempt", job.Attempt),
                Text(
                    "authorizationAssetId",
                    authorization.AssetId),
                Text(
                    "authorizationGrantId",
                    snapshot.Authorization.GrantId),
                Text(
                    "authorizationLifecycleVersion",
                    authorization.LifecycleVersion),
                Text(
                    "authorizationMetadataVersion",
                    authorization.MetadataVersion),
                Text(
                    "authorizationPageOrderVersion",
                    authorization.PageOrderVersion),
                Text(
                    "authorizationRestoreGeneration",
                    snapshot.Authorization.Generation.RestoreGeneration),
                Text(
                    "authorizationRevocationGeneration",
                    snapshot.Authorization.Generation.RevocationGeneration),
                Text(
                    "authorizationSourceRevision",
                    snapshot.Authorization.Generation.SourceRevision),
                Text(
                    "authorizationSourceSha256",
                    authorization.SourceSha256),
                Text(
                    "authorizationSpaceId",
                    authorization.SpaceId),
                Text(
                    "authorizedEffectFingerprint",
                    snapshot.AuthorizedEffectFingerprint),
                Text(
                    "claimClaimedAtUtc",
                    job.Claim?.ClaimedAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture)),
                Text(
                    "claimExpiresAtUtc",
                    job.Claim?.ExpiresAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture)),
                Text(
                    "claimOwnerId",
                    job.Claim?.OwnerId),
                Text(
                    "claimOwnershipToken",
                    job.Claim?.OwnershipToken),
                Text(
                    "createdAtUtc",
                    job.CreatedAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture)),
                Text("jobId", job.JobId),
                Text("jobRevision", job.Revision),
                Text("jobState", job.State.ToString()),
                Text(
                    "processorCapability",
                    request.Intent.Processor.Capability.ToString()),
                Text(
                    "processorInputDependencies",
                    ((int)request.Intent.Processor.InputDependencies)
                        .ToString(CultureInfo.InvariantCulture)),
                Text(
                    "processorKey",
                    request.Intent.Processor.ProcessorKey),
                Text(
                    "processorModelKey",
                    request.Intent.Processor.ModelKey),
                Text(
                    "processorModelVersion",
                    request.Intent.Processor.ModelVersion),
                Text(
                    "processorVersion",
                    request.Intent.Processor.ProcessorVersion),
                Text(
                    "reasonCode",
                    job.ReasonCode),
                Text("requestId", request.RequestId),
                Text("requestMode", request.Mode.ToString()),
                Text(
                    "requestPayloadFingerprint",
                    request.PayloadFingerprint),
                Text(
                    "requestedAtUtc",
                    request.RequestedAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture)),
                Text(
                    "requestIntentFingerprint",
                    request.IntentFingerprint),
                Text(
                    "requestIntentLocation",
                    requestLocation),
                Text(
                    "retryOfJobId",
                    request.RetryOfJobId),
                Text(
                    "selectedArtifactId",
                    job.ArtifactId),
                Text(
                    "updatedAtUtc",
                    job.UpdatedAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture))
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.job-snapshot.v1\n{canonical}");
    }

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        string? value) =>
        new(
            name,
            value is null
                ? AnalysisCanonicalValue.Null
                : AnalysisCanonicalValue.FromString(value));

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        Guid? value) =>
        Text(name, value?.ToString("N"));

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        int value) =>
        new(name, AnalysisCanonicalValue.FromInteger(value));

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        long value) =>
        new(name, AnalysisCanonicalValue.FromInteger(value));

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        long? value) =>
        new(
            name,
            value is long actual
                ? AnalysisCanonicalValue.FromInteger(actual)
                : AnalysisCanonicalValue.Null);
}
