using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal enum AnalysisJobOperationFamily
{
    Request,
    Claim,
    RenewClaim,
    Transition,
    Publication
}

internal sealed class AnalysisJobTransitionPersistenceRow
{
    public int SchemaVersion { get; set; } =
        AnalysisPersistenceRowCodec.CurrentSchemaVersion;

    public Guid TransitionId { get; set; }

    public Guid JobId { get; set; }

    public long ExpectedRevision { get; set; }

    public long AppliedRevision { get; set; }

    public AnalysisJobTransitionKind Kind { get; set; }

    public DateTimeOffset RecordedAtUtc { get; set; }

    public Guid? NewClaimOwnerId { get; set; }

    public Guid? NewClaimOwnershipToken { get; set; }

    public DateTimeOffset? NewClaimClaimedAtUtc { get; set; }

    public DateTimeOffset? NewClaimExpiresAtUtc { get; set; }

    public Guid? ClaimOwnerId { get; set; }

    public Guid? OwnershipToken { get; set; }

    public Guid? ArtifactId { get; set; }

    public string? ReasonCode { get; set; }

    public required string OperationFingerprint { get; set; }

    public required string ResultStatus { get; set; }

    public string? ResultReasonCode { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public required string RecordSha256 { get; set; }
}

internal sealed class AnalysisJobAcknowledgementPersistenceRow
{
    public int SchemaVersion { get; set; } =
        AnalysisPersistenceRowCodec.CurrentSchemaVersion;

    public Guid OperationId { get; set; }

    public AnalysisJobOperationFamily OperationFamily { get; set; }

    public required string PayloadFingerprint { get; set; }

    public Guid? JobId { get; set; }

    public required string ResultStatus { get; set; }

    public string? ReasonCode { get; set; }

    public string? SnapshotJson { get; set; }

    public int? SnapshotUtf8Bytes { get; set; }

    public string? SnapshotSha256 { get; set; }

    public string? PublicationJson { get; set; }

    public int? PublicationUtf8Bytes { get; set; }

    public string? PublicationSha256 { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public required string RecordSha256 { get; set; }
}

internal sealed record AnalysisJobAcknowledgementData(
    Guid OperationId,
    AnalysisJobOperationFamily OperationFamily,
    string PayloadFingerprint,
    Guid? JobId,
    string ResultStatus,
    AnalysisJobSnapshot? Snapshot,
    AnalysisArtifactPublicationRecord? Publication,
    AnalysisArtifactPublishResult? PublicationResult,
    string? ReasonCode);

internal static class AnalysisJobOperationPersistenceRowCodec
{
    private static readonly JsonSerializerOptions SnapshotJsonOptions =
        new()
        {
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling =
                JsonUnmappedMemberHandling.Disallow,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
            MaxDepth = AnalysisCanonicalJsonPolicy.MaximumDepth
        };

    public static AnalysisJobTransitionPersistenceRow EncodeTransition(
        AnalysisJobTransition transition,
        string operationFingerprint,
        long appliedRevision,
        string resultStatus,
        string? resultReasonCode,
        DateTimeOffset createdAtUtc)
    {
        ArgumentNullException.ThrowIfNull(transition);
        if (!Enum.IsDefined(transition.Kind)
            || transition.ExpectedRevision < 0
            || transition.ArtifactId == Guid.Empty
            || appliedRevision != checked(transition.ExpectedRevision + 1))
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Transition state or applied revision is invalid.");
        }
        ValidateTransitionClaimColumns(transition);
        ValidateTransitionStatus(resultStatus);
        DateTimeOffset recordedAtUtc =
            AnalysisPersistenceRowCodec.RequireUtc(
                transition.RecordedAtUtc,
                "transition.RecordedAtUtc");
        DateTimeOffset? newClaimClaimedAtUtc =
            AnalysisPersistenceRowCodec.RequireOptionalUtc(
                transition.NewClaim?.ClaimedAtUtc,
                "transition.NewClaimClaimedAtUtc");
        DateTimeOffset? newClaimExpiresAtUtc =
            AnalysisPersistenceRowCodec.RequireOptionalUtc(
                transition.NewClaim?.ExpiresAtUtc,
                "transition.NewClaimExpiresAtUtc");
        string canonicalOperationFingerprint =
            AnalysisPersistenceRowCodec.RequireSha256(
                operationFingerprint,
                "transition.OperationFingerprint");
        string? canonicalResultReason =
            RequireOptionalReason(resultReasonCode);
        DateTimeOffset canonicalCreatedAt =
            AnalysisPersistenceRowCodec.RequireUtc(
                createdAtUtc,
                "transition.CreatedAtUtc");
        if (canonicalCreatedAt < recordedAtUtc)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Transition result cannot predate the transition.");
        }
        return new AnalysisJobTransitionPersistenceRow
        {
            TransitionId = AnalysisPersistenceRowCodec.RequireGuid(
                transition.TransitionId,
                "transition.TransitionId"),
            JobId = AnalysisPersistenceRowCodec.RequireGuid(
                transition.JobId,
                "transition.JobId"),
            ExpectedRevision = transition.ExpectedRevision,
            AppliedRevision = appliedRevision,
            Kind = transition.Kind,
            RecordedAtUtc = recordedAtUtc,
            NewClaimOwnerId = transition.NewClaim?.OwnerId,
            NewClaimOwnershipToken =
                transition.NewClaim?.OwnershipToken,
            NewClaimClaimedAtUtc = newClaimClaimedAtUtc,
            NewClaimExpiresAtUtc = newClaimExpiresAtUtc,
            ClaimOwnerId = transition.ClaimOwnerId,
            OwnershipToken = transition.OwnershipToken,
            ArtifactId = transition.ArtifactId,
            ReasonCode = transition.ReasonCode,
            OperationFingerprint = canonicalOperationFingerprint,
            ResultStatus = resultStatus,
            ResultReasonCode = canonicalResultReason,
            CreatedAtUtc = canonicalCreatedAt,
            RecordSha256 = ComputeTransitionRowSha256(
                transition,
                canonicalOperationFingerprint,
                appliedRevision,
                resultStatus,
                canonicalResultReason,
                canonicalCreatedAt)
        };
    }

    public static AnalysisJobTransition DecodeTransition(
        AnalysisJobTransitionPersistenceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        AnalysisPersistenceRowCodec.RequireSchema(row.SchemaVersion);
        if (!Enum.IsDefined(row.Kind)
            || row.ExpectedRevision < 0)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Stored transition kind or expected revision is invalid.");
        }
        ValidateTransitionStatus(row.ResultStatus);
        string operationFingerprint =
            AnalysisPersistenceRowCodec.RequireSha256(
                row.OperationFingerprint,
                "transition.OperationFingerprint");
        string? resultReason =
            RequireOptionalReason(row.ResultReasonCode);
        DateTimeOffset createdAt =
            AnalysisPersistenceRowCodec.RequireUtc(
                row.CreatedAtUtc,
                "transition.CreatedAtUtc");
        DateTimeOffset recordedAt =
            AnalysisPersistenceRowCodec.RequireUtc(
                row.RecordedAtUtc,
                "transition.RecordedAtUtc");
        if (createdAt < recordedAt)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Transition result cannot predate the transition.");
        }
        var transition = new AnalysisJobTransition(
            AnalysisPersistenceRowCodec.RequireGuid(
                row.TransitionId,
                "transition.TransitionId"),
            AnalysisPersistenceRowCodec.RequireGuid(
                row.JobId,
                "transition.JobId"),
            row.ExpectedRevision,
            row.Kind,
            recordedAt,
            DecodeNewClaim(row),
            AnalysisPersistenceRowCodec.RequireOptionalGuid(
                row.ClaimOwnerId,
                "transition.ClaimOwnerId"),
            AnalysisPersistenceRowCodec.RequireOptionalGuid(
                row.OwnershipToken,
                "transition.OwnershipToken"),
            AnalysisPersistenceRowCodec.RequireOptionalGuid(
                row.ArtifactId,
                "transition.ArtifactId"),
            RequireOptionalReason(row.ReasonCode));
        ValidateTransitionClaimColumns(transition);
        if (row.AppliedRevision
                != checked(transition.ExpectedRevision + 1)
            || !string.Equals(
                AnalysisPersistenceRowCodec.RequireSha256(
                    row.RecordSha256,
                    "transition.RecordSha256"),
                ComputeTransitionRowSha256(
                    transition,
                    operationFingerprint,
                    row.AppliedRevision,
                    row.ResultStatus,
                    resultReason,
                    createdAt),
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                "Stored transition row hash does not match its payload.");
        }
        return transition;
    }

    public static AnalysisJobAcknowledgementPersistenceRow
        EncodeAcknowledgement(
            Guid operationId,
            AnalysisJobOperationFamily operationFamily,
            string payloadFingerprint,
            Guid? jobId,
            string resultStatus,
            string? reasonCode,
            AnalysisJobSnapshot? snapshot,
            AnalysisArtifactPublicationRecord? publication,
            DateTimeOffset createdAtUtc)
    {
        ValidateOperationStatus(operationFamily, resultStatus);
        ValidateAcknowledgementShape(
            operationFamily,
            resultStatus,
            jobId,
            snapshot,
            publication,
            reasonCode);
        string canonicalPayloadFingerprint =
            AnalysisPersistenceRowCodec.RequireSha256(
                payloadFingerprint,
                "ack.PayloadFingerprint");
        Guid? canonicalJobId =
            AnalysisPersistenceRowCodec.RequireOptionalGuid(
                jobId,
                "ack.JobId");
        string? canonicalReason = RequireOptionalReason(reasonCode);
        DateTimeOffset canonicalCreatedAt =
            AnalysisPersistenceRowCodec.RequireUtc(
                createdAtUtc,
                "ack.CreatedAtUtc");
        SnapshotPayload? payload = snapshot is null
            ? null
            : EncodeSnapshot(snapshot);
        PublicationPayload? publicationPayload =
            publication is null
                ? null
                : EncodePublication(
                    publication,
                    snapshot
                        ?? throw AnalysisPersistenceRowCodec.Invalid(
                            "Publication ACK requires a job snapshot."));
        return new AnalysisJobAcknowledgementPersistenceRow
        {
            OperationId = AnalysisPersistenceRowCodec.RequireGuid(
                operationId,
                "ack.OperationId"),
            OperationFamily = operationFamily,
            PayloadFingerprint = canonicalPayloadFingerprint,
            JobId = canonicalJobId,
            ResultStatus = resultStatus,
            ReasonCode = canonicalReason,
            SnapshotJson = payload?.Json,
            SnapshotUtf8Bytes = payload?.Utf8Bytes,
            SnapshotSha256 = payload?.Sha256,
            PublicationJson = publicationPayload?.Json,
            PublicationUtf8Bytes = publicationPayload?.Utf8Bytes,
            PublicationSha256 = publicationPayload?.Sha256,
            CreatedAtUtc = canonicalCreatedAt,
            RecordSha256 = ComputeAcknowledgementRowSha256(
                operationId,
                operationFamily,
                canonicalPayloadFingerprint,
                canonicalJobId,
                resultStatus,
                canonicalReason,
                payload,
                publicationPayload,
                canonicalCreatedAt)
        };
    }

    public static AnalysisJobAcknowledgementData DecodeAcknowledgement(
        AnalysisJobAcknowledgementPersistenceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        AnalysisPersistenceRowCodec.RequireSchema(row.SchemaVersion);
        Guid operationId = AnalysisPersistenceRowCodec.RequireGuid(
            row.OperationId,
            "ack.OperationId");
        string payloadFingerprint =
            AnalysisPersistenceRowCodec.RequireSha256(
                row.PayloadFingerprint,
                "ack.PayloadFingerprint");
        Guid? jobId = AnalysisPersistenceRowCodec.RequireOptionalGuid(
            row.JobId,
            "ack.JobId");
        string? reasonCode = RequireOptionalReason(row.ReasonCode);
        DateTimeOffset createdAt =
            AnalysisPersistenceRowCodec.RequireUtc(
                row.CreatedAtUtc,
                "ack.CreatedAtUtc");
        ValidateOperationStatus(
            row.OperationFamily,
            row.ResultStatus);
        SnapshotPayload? payload = DecodeSnapshotPayload(row);
        PublicationPayload? publicationPayload =
            DecodePublicationPayload(row);
        if (!string.Equals(
                AnalysisPersistenceRowCodec.RequireSha256(
                    row.RecordSha256,
                    "ack.RecordSha256"),
                ComputeAcknowledgementRowSha256(
                    operationId,
                    row.OperationFamily,
                    payloadFingerprint,
                    jobId,
                    row.ResultStatus,
                    reasonCode,
                    payload,
                    publicationPayload,
                    createdAt),
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                "Stored acknowledgement row hash does not match.");
        }
        AnalysisJobSnapshot? snapshot = payload is { } snapshotPayload
            ? AnalysisJobSnapshotJsonCodec.Decode(
                snapshotPayload.Json,
                snapshotPayload.Utf8Bytes,
                snapshotPayload.Sha256)
            : null;
        if (snapshot is not null
            && (jobId is null
                || jobId.Value != snapshot.Job.JobId))
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Acknowledgement job ID does not match its snapshot.");
        }
        AnalysisArtifactPublicationRecord? publication =
            publicationPayload is { } decodedPublicationPayload
                ? AnalysisArtifactPublicationAckJsonCodec.Decode(
                    decodedPublicationPayload.Json,
                    decodedPublicationPayload.Utf8Bytes,
                    decodedPublicationPayload.Sha256)
                : null;
        ValidateAcknowledgementShape(
            row.OperationFamily,
            row.ResultStatus,
            jobId,
            snapshot,
            publication,
            reasonCode);
        AnalysisArtifactPublishResult? publicationResult =
            row.OperationFamily == AnalysisJobOperationFamily.Publication
                ? DecodePublicationResult(
                    row.ResultStatus,
                    snapshot,
                    publication,
                    reasonCode)
                : null;
        return new(
            operationId,
            row.OperationFamily,
            payloadFingerprint,
            jobId,
            row.ResultStatus,
            snapshot,
            publication,
            publicationResult,
            reasonCode);
    }

    private static AnalysisJobClaim? DecodeNewClaim(
        AnalysisJobTransitionPersistenceRow row)
    {
        object?[] values =
        [
            row.NewClaimOwnerId,
            row.NewClaimOwnershipToken,
            row.NewClaimClaimedAtUtc,
            row.NewClaimExpiresAtUtc
        ];
        int present = values.Count(value => value is not null);
        if (present == 0)
            return null;
        if (present != values.Length)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Stored new-claim columns are only partially populated.");
        }
        return new AnalysisJobClaim(
            AnalysisPersistenceRowCodec.RequireRequiredGuid(
                row.NewClaimOwnerId,
                "transition.NewClaimOwnerId"),
            AnalysisPersistenceRowCodec.RequireRequiredGuid(
                row.NewClaimOwnershipToken,
                "transition.NewClaimOwnershipToken"),
            AnalysisPersistenceRowCodec.RequireRequiredUtc(
                row.NewClaimClaimedAtUtc,
                "transition.NewClaimClaimedAtUtc"),
            AnalysisPersistenceRowCodec.RequireRequiredUtc(
                row.NewClaimExpiresAtUtc,
                "transition.NewClaimExpiresAtUtc"));
    }

    private static void ValidateTransitionClaimColumns(
        AnalysisJobTransition transition)
    {
        if ((transition.ClaimOwnerId is null)
                != (transition.OwnershipToken is null)
            || transition.ClaimOwnerId == Guid.Empty
            || transition.OwnershipToken == Guid.Empty)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Transition claim authority columns are inconsistent.");
        }
    }

    private static string? RequireOptionalReason(string? value)
    {
        if (value is null)
            return null;
        return AnalysisPersistenceRowCodec.RequireText(
            value,
            "transition.ReasonCode",
            maximumLength: 512);
    }

    private static SnapshotPayload EncodeSnapshot(
        AnalysisJobSnapshot snapshot)
    {
        AnalysisJobPersistenceRow row =
            AnalysisJobPersistenceRowCodec.Encode(snapshot);
        string serialized;
        try
        {
            serialized = JsonSerializer.Serialize(
                row,
                SnapshotJsonOptions);
            serialized = AnalysisCanonicalJsonPolicy.Canonicalize(
                serialized);
        }
        catch (Exception error) when (
            error is JsonException
            or ArgumentException
            or InvalidOperationException)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                $"Job snapshot could not be serialized: {error.Message}");
        }
        return new(
            serialized,
            AnalysisPersistenceRowCodec.Utf8ByteCount(serialized),
            AnalysisPersistenceRowCodec.Sha256Utf8(serialized));
    }

    private static SnapshotPayload? DecodeSnapshotPayload(
        AnalysisJobAcknowledgementPersistenceRow row)
    {
        bool any = row.SnapshotJson is not null
            || row.SnapshotUtf8Bytes is not null
            || row.SnapshotSha256 is not null;
        if (!any)
            return null;
        if (row.SnapshotJson is null
            || row.SnapshotUtf8Bytes is null
            || row.SnapshotSha256 is null)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Acknowledgement snapshot columns are incomplete.");
        }
        return new(
            row.SnapshotJson,
            row.SnapshotUtf8Bytes.Value,
            AnalysisPersistenceRowCodec.RequireSha256(
                row.SnapshotSha256,
                "ack.SnapshotSha256"));
    }

    private static PublicationPayload EncodePublication(
        AnalysisArtifactPublicationRecord publication,
        AnalysisJobSnapshot snapshot)
    {
        AnalysisArtifactPublicationAckJson encoded =
            AnalysisArtifactPublicationAckJsonCodec.Encode(
                publication,
                snapshot.Authorization.Target);
        return new(
            encoded.Json,
            encoded.Utf8Bytes,
            encoded.Sha256);
    }

    private static PublicationPayload? DecodePublicationPayload(
        AnalysisJobAcknowledgementPersistenceRow row)
    {
        bool any = row.PublicationJson is not null
            || row.PublicationUtf8Bytes is not null
            || row.PublicationSha256 is not null;
        if (!any)
            return null;
        if (row.PublicationJson is null
            || row.PublicationUtf8Bytes is null
            || row.PublicationSha256 is null)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Acknowledgement publication columns are incomplete.");
        }
        return new(
            row.PublicationJson,
            row.PublicationUtf8Bytes.Value,
            AnalysisPersistenceRowCodec.RequireSha256(
                row.PublicationSha256,
                "ack.PublicationSha256"));
    }

    private static void ValidateAcknowledgementShape(
        AnalysisJobOperationFamily family,
        string status,
        Guid? jobId,
        AnalysisJobSnapshot? snapshot,
        AnalysisArtifactPublicationRecord? publication,
        string? reasonCode)
    {
        if (IsSuccessfulStatus(family, status))
        {
            if (snapshot is null
                || jobId is null
                || jobId.Value != snapshot.Job.JobId)
            {
                throw AnalysisPersistenceRowCodec.Invalid(
                    "Successful acknowledgement shape is invalid.");
            }
            if (family == AnalysisJobOperationFamily.Publication)
            {
                if (publication is null || reasonCode is not null)
                {
                    throw AnalysisPersistenceRowCodec.Invalid(
                        "Successful publication ACK shape is invalid.");
                }
                _ = AnalysisArtifactPublishResult.Completed(
                    Enum.Parse<AnalysisArtifactPublishStatus>(status),
                    publication,
                    snapshot);
            }
            else if (publication is not null)
            {
                throw AnalysisPersistenceRowCodec.Invalid(
                    "Only a publication ACK can carry a publication.");
            }
            return;
        }

        if (snapshot is not null
            || publication is not null
            || string.IsNullOrWhiteSpace(reasonCode))
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Rejected acknowledgement shape is invalid.");
        }
        if (family == AnalysisJobOperationFamily.Publication)
        {
            _ = AnalysisArtifactPublishResult.Failed(
                Enum.Parse<AnalysisArtifactPublishStatus>(status),
                reasonCode);
        }
    }

    private static AnalysisArtifactPublishResult DecodePublicationResult(
        string status,
        AnalysisJobSnapshot? snapshot,
        AnalysisArtifactPublicationRecord? publication,
        string? reasonCode)
    {
        AnalysisArtifactPublishStatus parsed =
            Enum.Parse<AnalysisArtifactPublishStatus>(status);
        return IsSuccessfulStatus(
            AnalysisJobOperationFamily.Publication,
            status)
                ? AnalysisArtifactPublishResult.Completed(
                    parsed,
                    publication
                        ?? throw AnalysisPersistenceRowCodec.Invalid(
                            "Publication ACK is missing its publication."),
                    snapshot
                        ?? throw AnalysisPersistenceRowCodec.Invalid(
                            "Publication ACK is missing its job snapshot."))
                : AnalysisArtifactPublishResult.Failed(
                    parsed,
                    reasonCode
                        ?? throw AnalysisPersistenceRowCodec.Invalid(
                            "Failed publication ACK is missing its reason."));
    }

    private static bool IsSuccessfulStatus(
        AnalysisJobOperationFamily family,
        string status) =>
        family switch
        {
            AnalysisJobOperationFamily.Request =>
                status is nameof(AnalysisJobRequestStatus.Created)
                    or nameof(AnalysisJobRequestStatus.Idempotent)
                    or nameof(AnalysisJobRequestStatus.Coalesced),
            AnalysisJobOperationFamily.Claim =>
                status is nameof(AnalysisClaimNextStatus.Claimed)
                    or nameof(AnalysisClaimNextStatus.ClaimReplayed),
            AnalysisJobOperationFamily.RenewClaim =>
                status is nameof(AnalysisLeaseRenewalStatus.Renewed)
                    or nameof(AnalysisLeaseRenewalStatus.Replayed),
            AnalysisJobOperationFamily.Transition =>
                status is nameof(AnalysisJobTransitionStatus.Applied)
                    or nameof(AnalysisJobTransitionStatus.Replayed),
            AnalysisJobOperationFamily.Publication =>
                status is nameof(
                    AnalysisArtifactPublishStatus.PublishedAndCompleted)
                    or nameof(AnalysisArtifactPublishStatus.Replayed)
                    or nameof(
                        AnalysisArtifactPublishStatus.ExistingSameTuple),
            _ => false
        };

    private static string ComputeTransitionRowSha256(
        AnalysisJobTransition transition,
        string operationFingerprint,
        long appliedRevision,
        string resultStatus,
        string? resultReasonCode,
        DateTimeOffset createdAtUtc)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                Text("appliedRevision", appliedRevision),
                Text("artifactId", transition.ArtifactId),
                Text("claimOwnerId", transition.ClaimOwnerId),
                Text("createdAtUtc", createdAtUtc.ToString("O",
                    CultureInfo.InvariantCulture)),
                Text("expectedRevision", transition.ExpectedRevision),
                Text("jobId", transition.JobId),
                Text("kind", transition.Kind.ToString()),
                Text("newClaimClaimedAtUtc",
                    transition.NewClaim?.ClaimedAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture)),
                Text("newClaimExpiresAtUtc",
                    transition.NewClaim?.ExpiresAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture)),
                Text("newClaimOwnerId", transition.NewClaim?.OwnerId),
                Text("newClaimOwnershipToken",
                    transition.NewClaim?.OwnershipToken),
                Text("operationFingerprint", operationFingerprint),
                Text("ownershipToken", transition.OwnershipToken),
                Text("reasonCode", transition.ReasonCode),
                Text("recordedAtUtc",
                    transition.RecordedAtUtc.ToUniversalTime().ToString(
                    "O",
                    CultureInfo.InvariantCulture)),
                Text("resultReasonCode", resultReasonCode),
                Text("resultStatus", resultStatus),
                Text("transitionId", transition.TransitionId)
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.job-transition-row.v1\n{canonical}");
    }

    private static string ComputeAcknowledgementRowSha256(
        Guid operationId,
        AnalysisJobOperationFamily family,
        string payloadFingerprint,
        Guid? jobId,
        string resultStatus,
        string? reasonCode,
        SnapshotPayload? snapshot,
        PublicationPayload? publication,
        DateTimeOffset createdAtUtc)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                Text("createdAtUtc", createdAtUtc.ToUniversalTime().ToString("O",
                    CultureInfo.InvariantCulture)),
                Text("jobId", jobId),
                Text("operationId", operationId),
                Text("operationFamily", family.ToString()),
                Text("payloadFingerprint", payloadFingerprint),
                Text("publicationJson", publication?.Json),
                Text("publicationSha256", publication?.Sha256),
                Text("publicationUtf8Bytes",
                    publication?.Utf8Bytes),
                Text("reasonCode", reasonCode),
                Text("resultStatus", resultStatus),
                Text("snapshotSha256", snapshot?.Sha256),
                Text("snapshotUtf8Bytes",
                    snapshot?.Utf8Bytes),
                Text("snapshotJson", snapshot?.Json)
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.job-ack-row.v1\n{canonical}");
    }

    private static void ValidateTransitionStatus(string status)
    {
        if (!Enum.TryParse(
                status,
                ignoreCase: false,
                out AnalysisJobTransitionStatus parsed)
            || !Enum.IsDefined(parsed)
            || parsed.ToString() != status)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Stored transition result status is invalid.");
        }
    }

    private static void ValidateOperationStatus(
        AnalysisJobOperationFamily family,
        string status)
    {
        bool valid = family switch
        {
            AnalysisJobOperationFamily.Request =>
                IsExactEnum<AnalysisJobRequestStatus>(status),
            AnalysisJobOperationFamily.Claim =>
                IsExactEnum<AnalysisClaimNextStatus>(status),
            AnalysisJobOperationFamily.RenewClaim =>
                IsExactEnum<AnalysisLeaseRenewalStatus>(status),
            AnalysisJobOperationFamily.Transition =>
                IsExactEnum<AnalysisJobTransitionStatus>(status),
            AnalysisJobOperationFamily.Publication =>
                IsExactEnum<AnalysisArtifactPublishStatus>(status),
            _ => false
        };
        if (!valid)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Stored operation result status is invalid.");
        }
    }

    private static bool IsExactEnum<T>(string value)
        where T : struct, Enum =>
        Enum.TryParse(value, ignoreCase: false, out T parsed)
        && Enum.IsDefined(parsed)
        && parsed.ToString() == value;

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
        int? value) =>
        new(
            name,
            value is int actual
                ? AnalysisCanonicalValue.FromInteger(actual)
                : AnalysisCanonicalValue.Null);

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        long value) =>
        new(name, AnalysisCanonicalValue.FromInteger(value));

    private readonly record struct SnapshotPayload(
        string Json,
        int Utf8Bytes,
        string Sha256);

    private readonly record struct PublicationPayload(
        string Json,
        int Utf8Bytes,
        string Sha256);
}

internal static class AnalysisJobSnapshotJsonCodec
{
    private static readonly JsonSerializerOptions Options =
        new()
        {
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling =
                JsonUnmappedMemberHandling.Disallow,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
            MaxDepth = AnalysisCanonicalJsonPolicy.MaximumDepth
        };

    public static AnalysisJobSnapshot Decode(
        string json,
        int utf8Bytes,
        string sha256)
    {
        AnalysisPersistenceRowCodec.RequireUtf8Hash(
            json,
            utf8Bytes,
            sha256,
            "ack.Snapshot");
        AnalysisCanonicalJsonPolicy.RequireCanonical(
            json,
            AnalysisContractCode.InvalidJob);
        try
        {
            AnalysisJobPersistenceRow row =
                JsonSerializer.Deserialize<AnalysisJobPersistenceRow>(
                    json,
                    Options)
                ?? throw AnalysisPersistenceRowCodec.Invalid(
                    "Job snapshot JSON decoded to null.");
            return AnalysisJobPersistenceRowCodec.Decode(row);
        }
        catch (Exception error) when (
            error is JsonException
            or NotSupportedException
            or ArgumentException
            or InvalidOperationException)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                $"Job snapshot JSON is invalid: {error.Message}");
        }
    }
}
