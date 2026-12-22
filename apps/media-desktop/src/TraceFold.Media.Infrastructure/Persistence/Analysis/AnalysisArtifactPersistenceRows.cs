using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed class AnalysisArtifactPersistenceRow
{
    [JsonRequired]
    public int SchemaVersion { get; set; } =
        AnalysisPersistenceRowCodec.CurrentSchemaVersion;

    public Guid ArtifactId { get; set; }

    public Guid CreatorJobId { get; set; }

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

    public int ArtifactSchemaVersion { get; set; }

    public required string ArtifactSchemaKey { get; set; }

    public AnalysisArtifactKind ArtifactKind { get; set; }

    public required string CanonicalPayloadJson { get; set; }

    public int PayloadUtf8Bytes { get; set; }

    public required string PayloadSha256 { get; set; }

    public required string ParentArtifactIds { get; set; }

    public Guid? SupersedesArtifactId { get; set; }

    public AnalysisArtifactState ArtifactState { get; set; }

    public string? InvalidationReason { get; set; }

    public long ArtifactRevision { get; set; }

    public DateTimeOffset GeneratedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public required string RecordSha256 { get; set; }
}

internal sealed class AnalysisArtifactPublicationPersistenceRow
{
    [JsonRequired]
    public int SchemaVersion { get; set; } =
        AnalysisPersistenceRowCodec.CurrentSchemaVersion;

    public Guid ArtifactId { get; set; }

    public Guid CreatorJobId { get; set; }

    public required string IntentFingerprint { get; set; }

    public int ArtifactSchemaVersion { get; set; }

    public required string ArtifactSchemaKey { get; set; }

    public AnalysisArtifactKind ArtifactKind { get; set; }

    public required string PayloadSha256 { get; set; }

    public required string ParentArtifactIds { get; set; }

    public Guid? SupersedesArtifactId { get; set; }

    public required string PublicationKeyFingerprint { get; set; }

    public required string ManualStateFingerprint { get; set; }

    public DateTimeOffset PublishedAtUtc { get; set; }

    public required string RecordSha256 { get; set; }
}

internal sealed class AnalysisArtifactSelectionPersistenceRow
{
    public int SchemaVersion { get; set; } =
        AnalysisPersistenceRowCodec.CurrentSchemaVersion;

    public Guid JobId { get; set; }

    public Guid ArtifactId { get; set; }

    public AnalysisArtifactKind ArtifactKind { get; set; }

    public required string IntentFingerprint { get; set; }

    public DateTimeOffset SelectedAtUtc { get; set; }

    public required string RecordSha256 { get; set; }
}

internal sealed class AnalysisArtifactPublicationAckPayload
{
    [JsonRequired]
    public int SchemaVersion { get; set; } =
        AnalysisPersistenceRowCodec.CurrentSchemaVersion;

    public required AnalysisArtifactPersistenceRow Artifact { get; set; }

    public required AnalysisArtifactPublicationPersistenceRow Publication
    {
        get;
        set;
    }
}

internal sealed record AnalysisArtifactPublicationAckJson(
    string Json,
    int Utf8Bytes,
    string Sha256);

internal static class AnalysisArtifactPersistenceRowCodec
{
    public static AnalysisArtifactPersistenceRow Encode(
        AnalysisArtifact artifact,
        AnalysisTargetIdentity intentTarget)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(intentTarget);
        if (artifact.Intent.SpaceId != intentTarget.SpaceId
            || artifact.Intent.AssetId != intentTarget.AssetId
            || !artifact.Intent.MatchesCurrentInput(intentTarget))
        {
            throw AnalysisPersistenceRowCodec.InvalidIdentityFailure(
                "Artifact intent does not match its stored target.");
        }
        LocatorColumns locator =
            AnalysisPersistenceRowCodec.EncodeLocator(
                artifact.Intent.Locator);
        DateTimeOffset generatedAtUtc =
            AnalysisPersistenceRowCodec.RequireUtc(
                artifact.GeneratedAtUtc,
                "artifact.GeneratedAtUtc");
        DateTimeOffset updatedAtUtc =
            AnalysisPersistenceRowCodec.RequireUtc(
                artifact.UpdatedAtUtc,
                "artifact.UpdatedAtUtc");
        return new AnalysisArtifactPersistenceRow
        {
            ArtifactId = artifact.ArtifactId,
            CreatorJobId = artifact.JobId,
            IntentSpaceId = artifact.Intent.SpaceId,
            IntentAssetId = artifact.Intent.AssetId,
            IntentSourceSha256 =
                artifact.Intent.InputVersions.SourceSha256,
            IntentMetadataVersion = intentTarget.MetadataVersion,
            IntentPageOrderVersion =
                intentTarget.PageOrderVersion,
            IntentLifecycleVersion = intentTarget.LifecycleVersion,
            ProcessorKey = artifact.Intent.Processor.ProcessorKey,
            ProcessorVersion =
                artifact.Intent.Processor.ProcessorVersion,
            Capability = artifact.Intent.Processor.Capability,
            InputDependencies =
                artifact.Intent.Processor.InputDependencies,
            ModelKey = artifact.Intent.Processor.ModelKey,
            ModelVersion = artifact.Intent.Processor.ModelVersion,
            IntentLocatorKind = locator.Kind,
            IntentLocatorData = locator.Data,
            ParameterFingerprint =
                artifact.Intent.ParameterFingerprint,
            IntentFingerprint =
                AnalysisIntentCanonicalIdentity.ComputeFingerprint(
                    artifact.Intent),
            ArtifactSchemaVersion = artifact.SchemaVersion,
            ArtifactSchemaKey = artifact.SchemaKey,
            ArtifactKind = artifact.Kind,
            CanonicalPayloadJson = artifact.CanonicalPayloadJson,
            PayloadUtf8Bytes =
                AnalysisPersistenceRowCodec.Utf8ByteCount(
                    artifact.CanonicalPayloadJson),
            PayloadSha256 = artifact.PayloadSha256,
            ParentArtifactIds =
                AnalysisPersistenceRowCodec.EncodeGuids(
                    artifact.ParentArtifactIds),
            SupersedesArtifactId = artifact.SupersedesArtifactId,
            ArtifactState = artifact.State,
            InvalidationReason = artifact.InvalidationReason,
            ArtifactRevision = artifact.Revision,
            GeneratedAtUtc = generatedAtUtc,
            UpdatedAtUtc = updatedAtUtc,
            RecordSha256 = ComputeArtifactRowSha256(
                artifact,
                intentTarget)
        };
    }

    public static AnalysisArtifact Decode(
        AnalysisArtifactPersistenceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        AnalysisPersistenceRowCodec.RequireSchema(row.SchemaVersion);
        string recordSha256 =
            AnalysisPersistenceRowCodec.RequireSha256(
                row.RecordSha256,
                "artifact.RecordSha256");
        AnalysisTargetIdentity target = AnalysisTargetIdentity.Create(
            AnalysisPersistenceRowCodec.RequireGuid(
                row.IntentSpaceId,
                "artifact.IntentSpaceId"),
            AnalysisPersistenceRowCodec.RequireGuid(
                row.IntentAssetId,
                "artifact.IntentAssetId"),
            AnalysisPersistenceRowCodec.RequireSha256(
                row.IntentSourceSha256,
                "artifact.IntentSourceSha256"),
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
            target,
            processor,
            AnalysisPersistenceRowCodec.DecodeLocator(
                row.IntentLocatorKind,
                row.IntentLocatorData),
            AnalysisPersistenceRowCodec.RequireSha256(
                row.ParameterFingerprint,
                "artifact.ParameterFingerprint"));
        string intentFingerprint =
            AnalysisPersistenceRowCodec.RequireSha256(
                row.IntentFingerprint,
                "artifact.IntentFingerprint");
        if (!string.Equals(
                AnalysisIntentCanonicalIdentity.ComputeFingerprint(intent),
                intentFingerprint,
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                "Stored artifact intent fingerprint does not match.");
        }
        string payload = AnalysisCanonicalJsonPolicy.RequireCanonical(
            row.CanonicalPayloadJson,
            AnalysisContractCode.InvalidArtifact);
        AnalysisPersistenceRowCodec.RequireUtf8Hash(
            payload,
            row.PayloadUtf8Bytes,
            row.PayloadSha256,
            "artifact.Payload");
        var draft = new AnalysisArtifactDraft(
            row.ArtifactSchemaVersion,
            row.ArtifactSchemaKey,
            row.ArtifactKind,
            payload,
            AnalysisPersistenceRowCodec.DecodeGuids(
                row.ParentArtifactIds),
            row.SupersedesArtifactId);
        AnalysisArtifact artifact = AnalysisArtifact.Create(
            AnalysisPersistenceRowCodec.RequireGuid(
                row.ArtifactId,
                "artifact.ArtifactId"),
            AnalysisPersistenceRowCodec.RequireGuid(
                row.CreatorJobId,
                "artifact.CreatorJobId"),
            intent,
            draft,
            AnalysisPersistenceRowCodec.RequireUtc(
                row.GeneratedAtUtc,
                "artifact.GeneratedAtUtc"));
        artifact = RestoreState(row, artifact);
        if (!string.Equals(
                recordSha256,
                ComputeArtifactRowSha256(artifact, target),
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                "Stored artifact row hash does not match its payload.");
        }
        return artifact;
    }

    public static AnalysisArtifactPublicationPersistenceRow Encode(
        AnalysisArtifactPublicationRecord publication)
    {
        ArgumentNullException.ThrowIfNull(publication);
        AnalysisArtifact artifact = publication.Artifact;
        string manualStateFingerprint =
            AnalysisPersistenceRowCodec.RequireSha256(
                publication.ManualStateFingerprint,
                "publication.ManualStateFingerprint");
        string publicationKeyFingerprint =
            AnalysisPersistenceRowCodec.RequireSha256(
                publication.Key.Fingerprint,
                "publication.KeyFingerprint");
        DateTimeOffset publishedAtUtc =
            AnalysisPersistenceRowCodec.RequireUtc(
                publication.PublishedAtUtc,
                "publication.PublishedAtUtc");
        return new AnalysisArtifactPublicationPersistenceRow
        {
            ArtifactId = artifact.ArtifactId,
            CreatorJobId = publication.CreatorJobId,
            IntentFingerprint =
                AnalysisIntentCanonicalIdentity.ComputeFingerprint(
                    artifact.Intent),
            ArtifactSchemaVersion = artifact.SchemaVersion,
            ArtifactSchemaKey = artifact.SchemaKey,
            ArtifactKind = artifact.Kind,
            PayloadSha256 = artifact.PayloadSha256,
            ParentArtifactIds =
                AnalysisPersistenceRowCodec.EncodeGuids(
                    artifact.ParentArtifactIds),
            SupersedesArtifactId = artifact.SupersedesArtifactId,
            PublicationKeyFingerprint = publicationKeyFingerprint,
            ManualStateFingerprint = manualStateFingerprint,
            PublishedAtUtc = publishedAtUtc,
            RecordSha256 = ComputePublicationRowSha256(
                artifact,
                publication.CreatorJobId,
                manualStateFingerprint,
                publicationKeyFingerprint,
                publishedAtUtc)
        };
    }

    public static AnalysisArtifactPublicationRecord DecodePublication(
        AnalysisArtifactPublicationPersistenceRow row,
        AnalysisArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(artifact);
        AnalysisPersistenceRowCodec.RequireSchema(row.SchemaVersion);
        if (row.ArtifactId != artifact.ArtifactId
            || row.CreatorJobId != artifact.JobId
            || row.ArtifactSchemaVersion != artifact.SchemaVersion
            || !string.Equals(
                row.ArtifactSchemaKey,
                artifact.SchemaKey,
                StringComparison.Ordinal)
            || row.ArtifactKind != artifact.Kind
            || !string.Equals(
                AnalysisPersistenceRowCodec.RequireSha256(
                    row.PayloadSha256,
                    "publication.PayloadSha256"),
                artifact.PayloadSha256,
                StringComparison.Ordinal)
            || !string.Equals(
                row.IntentFingerprint,
                AnalysisIntentCanonicalIdentity.ComputeFingerprint(
                    artifact.Intent),
                StringComparison.Ordinal)
            || !string.Equals(
                row.ParentArtifactIds,
                AnalysisPersistenceRowCodec.EncodeGuids(
                    artifact.ParentArtifactIds),
                StringComparison.Ordinal)
            || row.SupersedesArtifactId
                != artifact.SupersedesArtifactId)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Publication columns do not match their artifact.");
        }
        var publication = new AnalysisArtifactPublicationRecord(
            artifact,
            AnalysisPersistenceRowCodec.RequireSha256(
                row.ManualStateFingerprint,
                "publication.ManualStateFingerprint"),
            AnalysisPersistenceRowCodec.RequireUtc(
                row.PublishedAtUtc,
                "publication.PublishedAtUtc"));
        if (!string.Equals(
                AnalysisPersistenceRowCodec.RequireSha256(
                    row.PublicationKeyFingerprint,
                    "publication.KeyFingerprint"),
                publication.Key.Fingerprint,
                StringComparison.Ordinal)
            || !string.Equals(
                AnalysisPersistenceRowCodec.RequireSha256(
                    row.RecordSha256,
                    "publication.RecordSha256"),
                ComputePublicationRowSha256(
                    publication.Artifact,
                    publication.CreatorJobId,
                    publication.ManualStateFingerprint,
                    publication.Key.Fingerprint,
                    publication.PublishedAtUtc),
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                "Stored publication hash does not match its payload.");
        }
        return publication;
    }

    public static AnalysisArtifactSelectionPersistenceRow
        EncodeSelection(
            Guid selectedJobId,
            AnalysisArtifact artifact,
            DateTimeOffset selectedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        DateTimeOffset selected =
            AnalysisPersistenceRowCodec.RequireUtc(
                selectedAtUtc,
                "selection.SelectedAtUtc");
        if (selected < artifact.GeneratedAtUtc)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Artifact cannot be selected before it was generated.");
        }
        string intentFingerprint =
            AnalysisIntentCanonicalIdentity.ComputeFingerprint(
                artifact.Intent);
        return new AnalysisArtifactSelectionPersistenceRow
        {
            JobId = AnalysisPersistenceRowCodec.RequireGuid(
                selectedJobId,
                "selection.JobId"),
            ArtifactId = artifact.ArtifactId,
            ArtifactKind = artifact.Kind,
            IntentFingerprint = intentFingerprint,
            SelectedAtUtc = selected,
            RecordSha256 = ComputeSelectionSha256(
                selectedJobId,
                artifact.ArtifactId,
                artifact.Kind,
                intentFingerprint,
                selected)
        };
    }

    public static void ValidateSelection(
        AnalysisArtifactSelectionPersistenceRow row,
        AnalysisArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(artifact);
        AnalysisPersistenceRowCodec.RequireSchema(row.SchemaVersion);
        Guid selectedJobId = AnalysisPersistenceRowCodec.RequireGuid(
            row.JobId,
            "selection.JobId");
        string intentFingerprint =
            AnalysisIntentCanonicalIdentity.ComputeFingerprint(
                artifact.Intent);
        DateTimeOffset selectedAt =
            AnalysisPersistenceRowCodec.RequireUtc(
                row.SelectedAtUtc,
                "selection.SelectedAtUtc");
        if (row.ArtifactId != artifact.ArtifactId
            || row.ArtifactKind != artifact.Kind
            || !string.Equals(
                row.IntentFingerprint,
                intentFingerprint,
                StringComparison.Ordinal)
            || selectedAt < artifact.GeneratedAtUtc
            || !string.Equals(
                AnalysisPersistenceRowCodec.RequireSha256(
                    row.RecordSha256,
                    "selection.RecordSha256"),
                ComputeSelectionSha256(
                    selectedJobId,
                    artifact.ArtifactId,
                    artifact.Kind,
                    intentFingerprint,
                    selectedAt),
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Artifact selection does not match its row.");
        }
    }

    private static AnalysisArtifact RestoreState(
        AnalysisArtifactPersistenceRow row,
        AnalysisArtifact artifact)
    {
        if (row.ArtifactState == AnalysisArtifactState.Fresh)
        {
            if (row.ArtifactRevision != 1
                || row.InvalidationReason is not null
                || row.UpdatedAtUtc != artifact.UpdatedAtUtc)
            {
                throw AnalysisPersistenceRowCodec.Invalid(
                    "Fresh artifact state columns are inconsistent.");
            }
            return artifact;
        }
        if (row.ArtifactState is not (
                AnalysisArtifactState.Stale
                or AnalysisArtifactState.Invalidated)
            || row.ArtifactRevision != 2
            || string.IsNullOrWhiteSpace(row.InvalidationReason))
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Unavailable artifact state columns are inconsistent.");
        }
        DateTimeOffset updatedAt =
            AnalysisPersistenceRowCodec.RequireUtc(
                row.UpdatedAtUtc,
                "artifact.UpdatedAtUtc");
        return row.ArtifactState == AnalysisArtifactState.Stale
            ? artifact.MarkStale(row.InvalidationReason, updatedAt)
            : artifact.Invalidate(row.InvalidationReason, updatedAt);
    }

    private static string ComputeArtifactRowSha256(
        AnalysisArtifact artifact,
        AnalysisTargetIdentity intentTarget)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                Text("artifactId", artifact.ArtifactId),
                Text("artifactKind", artifact.Kind.ToString()),
                Text("artifactRevision", artifact.Revision),
                Text("artifactSchemaKey", artifact.SchemaKey),
                Text("artifactSchemaVersion", artifact.SchemaVersion),
                Text("artifactState", artifact.State.ToString()),
                Text(
                    "canonicalPayloadJson",
                    artifact.CanonicalPayloadJson),
                Text("creatorJobId", artifact.JobId),
                Text(
                    "generatedAtUtc",
                    artifact.GeneratedAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture)),
                Text(
                    "intentFingerprint",
                    AnalysisIntentCanonicalIdentity.ComputeFingerprint(
                        artifact.Intent)),
                Text(
                    "intentLifecycleVersion",
                    intentTarget.LifecycleVersion),
                Text(
                    "intentMetadataVersion",
                    intentTarget.MetadataVersion),
                Text(
                    "intentPageOrderVersion",
                    intentTarget.PageOrderVersion),
                Text(
                    "invalidationReason",
                    artifact.InvalidationReason),
                Text(
                    "parentArtifactIds",
                    AnalysisPersistenceRowCodec.EncodeGuids(
                        artifact.ParentArtifactIds)),
                Text("payloadSha256", artifact.PayloadSha256),
                Text(
                    "supersedesArtifactId",
                    artifact.SupersedesArtifactId),
                Text(
                    "updatedAtUtc",
                    artifact.UpdatedAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture))
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.artifact-row.v1\n{canonical}");
    }

    private static string ComputePublicationRowSha256(
        AnalysisArtifact artifact,
        Guid creatorJobId,
        string manualStateFingerprint,
        string publicationKeyFingerprint,
        DateTimeOffset publishedAtUtc)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                Text(
                    "artifactId",
                    artifact.ArtifactId),
                Text("creatorJobId", creatorJobId),
                Text(
                    "manualStateFingerprint",
                    manualStateFingerprint),
                Text(
                    "publicationKeyFingerprint",
                    publicationKeyFingerprint),
                Text(
                    "publishedAtUtc",
                    publishedAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture))
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.artifact-publication-row.v1\n{canonical}");
    }

    private static string ComputeSelectionSha256(
        Guid selectedJobId,
        Guid artifactId,
        AnalysisArtifactKind artifactKind,
        string intentFingerprint,
        DateTimeOffset selectedAtUtc)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                Text("artifactId", artifactId),
                Text("artifactKind", artifactKind.ToString()),
                Text("intentFingerprint", intentFingerprint),
                Text("jobId", selectedJobId),
                Text(
                    "selectedAtUtc",
                    selectedAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture))
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.artifact-selection-row.v1\n{canonical}");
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

internal static class AnalysisArtifactPublicationAckJsonCodec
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

    public static AnalysisArtifactPublicationAckJson Encode(
        AnalysisArtifactPublicationRecord publication,
        AnalysisTargetIdentity intentTarget)
    {
        ArgumentNullException.ThrowIfNull(publication);
        var payload = new AnalysisArtifactPublicationAckPayload
        {
            Artifact = AnalysisArtifactPersistenceRowCodec.Encode(
                publication.Artifact,
                intentTarget),
            Publication =
                AnalysisArtifactPersistenceRowCodec.Encode(publication)
        };
        string json;
        try
        {
            json = JsonSerializer.Serialize(payload, Options);
            json = AnalysisCanonicalJsonPolicy.Canonicalize(json);
        }
        catch (Exception error) when (
            error is JsonException
            or NotSupportedException
            or ArgumentException
            or InvalidOperationException)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                $"Publication ACK JSON could not be serialized: {error.Message}");
        }
        return new(
            json,
            AnalysisPersistenceRowCodec.Utf8ByteCount(json),
            AnalysisPersistenceRowCodec.Sha256Utf8(json));
    }

    public static AnalysisArtifactPublicationRecord Decode(
        string json,
        int utf8Bytes,
        string sha256)
    {
        AnalysisPersistenceRowCodec.RequireUtf8Hash(
            json,
            utf8Bytes,
            sha256,
            "ack.Publication");
        AnalysisCanonicalJsonPolicy.RequireCanonical(
            json,
            AnalysisContractCode.InvalidArtifact);
        try
        {
            AnalysisArtifactPublicationAckPayload payload =
                JsonSerializer.Deserialize<
                    AnalysisArtifactPublicationAckPayload>(
                    json,
                    Options)
                ?? throw AnalysisPersistenceRowCodec.Invalid(
                    "Publication ACK JSON decoded to null.");
            AnalysisPersistenceRowCodec.RequireSchema(
                payload.SchemaVersion);
            AnalysisArtifact artifact =
                AnalysisArtifactPersistenceRowCodec.Decode(
                    payload.Artifact);
            return AnalysisArtifactPersistenceRowCodec
                .DecodePublication(
                    payload.Publication,
                    artifact);
        }
        catch (Exception error) when (
            error is JsonException
            or NotSupportedException
            or ArgumentException
            or InvalidOperationException)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                $"Publication ACK JSON is invalid: {error.Message}");
        }
    }
}
