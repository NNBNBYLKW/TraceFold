using System.Security.Cryptography;
using System.Text;

namespace TraceFold.Media.Domain.Analysis;

public enum AnalysisArtifactState
{
    Fresh,
    Stale,
    Invalidated
}

public enum AnalysisManualRevisionKind
{
    Correction,
    Confirmation,
    Rejection,
    Assignment,
    Deletion
}

public sealed record AnalysisArtifactDraft
{
    public AnalysisArtifactDraft(
        int schemaVersion,
        string schemaKey,
        AnalysisArtifactKind kind,
        string canonicalPayloadJson,
        IEnumerable<Guid> parentArtifactIds,
        Guid? supersedesArtifactId = null)
    {
        string normalizedSchemaKey = schemaKey?.Trim() ?? string.Empty;
        if (schemaVersion <= 0
            || normalizedSchemaKey.Length == 0
            || normalizedSchemaKey.Any(char.IsControl)
            || !Enum.IsDefined(kind)
            || string.IsNullOrWhiteSpace(canonicalPayloadJson)
            || supersedesArtifactId == Guid.Empty)
        {
            throw Invalid();
        }
        string normalizedPayload = AnalysisCanonicalJsonPolicy.RequireCanonical(
            canonicalPayloadJson,
            AnalysisContractCode.InvalidArtifact);
        SchemaVersion = schemaVersion;
        SchemaKey = normalizedSchemaKey;
        Kind = kind;
        CanonicalPayloadJson = normalizedPayload;
        Guid[] parents = (parentArtifactIds ?? Array.Empty<Guid>()).ToArray();
        if (parents.Any(id => id == Guid.Empty)
            || parents.Distinct().Count() != parents.Length)
        {
            throw Invalid();
        }
        ParentArtifactIds = Array.AsReadOnly(
            parents.OrderBy(id => id).ToArray());
        SupersedesArtifactId = supersedesArtifactId;
    }

    public int SchemaVersion { get; }

    public string SchemaKey { get; }

    public AnalysisArtifactKind Kind { get; }

    public string CanonicalPayloadJson { get; }

    public IReadOnlyList<Guid> ParentArtifactIds { get; }

    public Guid? SupersedesArtifactId { get; }

    private static AnalysisContractException Invalid() =>
        new(AnalysisContractCode.InvalidArtifact);
}

public sealed record AnalysisArtifact
{
    private AnalysisArtifact(
        Guid artifactId,
        Guid jobId,
        AnalysisIntentIdentity intent,
        int schemaVersion,
        string schemaKey,
        AnalysisArtifactKind kind,
        string canonicalPayloadJson,
        string payloadSha256,
        IReadOnlyList<Guid> parentArtifactIds,
        Guid? supersedesArtifactId,
        AnalysisArtifactState state,
        string? invalidationReason,
        long revision,
        DateTimeOffset generatedAtUtc,
        DateTimeOffset updatedAtUtc)
    {
        ArtifactId = artifactId;
        JobId = jobId;
        Intent = intent;
        SchemaVersion = schemaVersion;
        SchemaKey = schemaKey;
        Kind = kind;
        CanonicalPayloadJson = canonicalPayloadJson;
        PayloadSha256 = payloadSha256;
        ParentArtifactIds = parentArtifactIds;
        SupersedesArtifactId = supersedesArtifactId;
        State = state;
        InvalidationReason = invalidationReason;
        Revision = revision;
        GeneratedAtUtc = generatedAtUtc;
        UpdatedAtUtc = updatedAtUtc;
    }

    public Guid ArtifactId { get; }

    public Guid JobId { get; }

    public AnalysisIntentIdentity Intent { get; }

    public int SchemaVersion { get; }

    public string SchemaKey { get; }

    public AnalysisArtifactKind Kind { get; }

    public string CanonicalPayloadJson { get; }

    public string PayloadSha256 { get; }

    public IReadOnlyList<Guid> ParentArtifactIds { get; }

    public Guid? SupersedesArtifactId { get; }

    public AnalysisArtifactState State { get; }

    public string? InvalidationReason { get; }

    public long Revision { get; }

    public DateTimeOffset GeneratedAtUtc { get; }

    public DateTimeOffset UpdatedAtUtc { get; }

    public static AnalysisArtifact Create(
        Guid artifactId,
        Guid jobId,
        AnalysisIntentIdentity intent,
        AnalysisArtifactDraft draft,
        DateTimeOffset generatedAtUtc)
    {
        if (artifactId == Guid.Empty
            || jobId == Guid.Empty
            || intent is null
            || draft is null
            || !IsOutputKind(
                intent.Processor.Capability,
                draft.Kind)
            || draft.ParentArtifactIds.Contains(artifactId)
            || draft.SupersedesArtifactId == artifactId
            || generatedAtUtc == default)
        {
            throw Invalid();
        }
        return new(
            artifactId,
            jobId,
            intent,
            draft.SchemaVersion,
            draft.SchemaKey,
            draft.Kind,
            draft.CanonicalPayloadJson,
            Hash(draft.CanonicalPayloadJson),
            draft.ParentArtifactIds,
            draft.SupersedesArtifactId,
            AnalysisArtifactState.Fresh,
            invalidationReason: null,
            revision: 1,
            generatedAtUtc,
            generatedAtUtc);
    }

    public AnalysisArtifact MarkStale(
        string reason,
        DateTimeOffset updatedAtUtc) =>
        MarkUnavailable(AnalysisArtifactState.Stale, reason, updatedAtUtc);

    public AnalysisArtifact Invalidate(
        string reason,
        DateTimeOffset updatedAtUtc) =>
        MarkUnavailable(
            AnalysisArtifactState.Invalidated,
            reason,
            updatedAtUtc);

    private AnalysisArtifact MarkUnavailable(
        AnalysisArtifactState state,
        string reason,
        DateTimeOffset updatedAtUtc)
    {
        if (State != AnalysisArtifactState.Fresh
            || string.IsNullOrWhiteSpace(reason)
            || updatedAtUtc < UpdatedAtUtc)
        {
            throw Invalid();
        }
        return new(
            ArtifactId,
            JobId,
            Intent,
            SchemaVersion,
            SchemaKey,
            Kind,
            CanonicalPayloadJson,
            PayloadSha256,
            ParentArtifactIds,
            SupersedesArtifactId,
            state,
            reason,
            checked(Revision + 1),
            GeneratedAtUtc,
            updatedAtUtc);
    }

    private static AnalysisContractException Invalid() =>
        new(AnalysisContractCode.InvalidArtifact);

    private static bool IsOutputKind(
        AnalysisCapability capability,
        AnalysisArtifactKind kind) =>
        capability switch
        {
            AnalysisCapability.MetadataRuleCandidates =>
                kind == AnalysisArtifactKind.MetadataTagCandidates,
            AnalysisCapability.Ocr =>
                kind == AnalysisArtifactKind.OcrText,
            AnalysisCapability.Transcription =>
                kind == AnalysisArtifactKind.AudioTranscript,
            AnalysisCapability.FaceClustering =>
                kind == AnalysisArtifactKind.FaceClusters,
            _ => false
        };

    private static string Hash(string value) =>
        Convert.ToHexString(
            SHA256.HashData(
                new UTF8Encoding(false, true).GetBytes(value)));
}

public sealed record AnalysisManualScope
{
    public AnalysisManualScope(
        Guid spaceId,
        Guid assetId,
        AnalysisArtifactKind kind,
        AnalysisLocator locator)
    {
        if (spaceId == Guid.Empty
            || assetId == Guid.Empty
            || !Enum.IsDefined(kind)
            || locator is null)
        {
            throw Invalid();
        }
        SpaceId = spaceId;
        AssetId = assetId;
        Kind = kind;
        Locator = locator;
    }

    public Guid SpaceId { get; }

    public Guid AssetId { get; }

    public AnalysisArtifactKind Kind { get; }

    public AnalysisLocator Locator { get; }

    private static AnalysisContractException Invalid() =>
        new(AnalysisContractCode.InvalidManualRevision);
}

public sealed record AnalysisManualRevision
{
    private AnalysisManualRevision(
        Guid revisionId,
        AnalysisManualScope scope,
        AnalysisTargetIdentity createdAgainst,
        AnalysisManualRevisionKind kind,
        long revision,
        string canonicalValueJson,
        string valueSha256,
        Guid? supersedesRevisionId,
        bool excludesMachineResult,
        DateTimeOffset createdAtUtc)
    {
        RevisionId = revisionId;
        Scope = scope;
        CreatedAgainst = createdAgainst;
        Kind = kind;
        Revision = revision;
        CanonicalValueJson = canonicalValueJson;
        ValueSha256 = valueSha256;
        SupersedesRevisionId = supersedesRevisionId;
        ExcludesMachineResult = excludesMachineResult;
        CreatedAtUtc = createdAtUtc;
    }

    public Guid RevisionId { get; }

    public AnalysisManualScope Scope { get; }

    public AnalysisTargetIdentity CreatedAgainst { get; }

    public AnalysisManualRevisionKind Kind { get; }

    public long Revision { get; }

    public string CanonicalValueJson { get; }

    public string ValueSha256 { get; }

    public Guid? SupersedesRevisionId { get; }

    public bool ExcludesMachineResult { get; }

    public DateTimeOffset CreatedAtUtc { get; }

    public static AnalysisManualRevision Create(
        Guid revisionId,
        AnalysisManualScope scope,
        AnalysisTargetIdentity createdAgainst,
        AnalysisManualRevisionKind kind,
        long revision,
        string canonicalValueJson,
        Guid? supersedesRevisionId,
        bool excludesMachineResult,
        DateTimeOffset createdAtUtc)
    {
        if (revisionId == Guid.Empty
            || scope is null
            || createdAgainst is null
            || createdAgainst.SpaceId != scope.SpaceId
            || createdAgainst.AssetId != scope.AssetId
            || !Enum.IsDefined(kind)
            || revision <= 0
            || string.IsNullOrWhiteSpace(canonicalValueJson)
            || supersedesRevisionId == Guid.Empty
            || supersedesRevisionId == revisionId
            || createdAtUtc == default)
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidManualRevision);
        }
        string normalizedValue = AnalysisCanonicalJsonPolicy.RequireCanonical(
            canonicalValueJson,
            AnalysisContractCode.InvalidManualRevision);
        return new(
            revisionId,
            scope,
            createdAgainst,
            kind,
            revision,
            normalizedValue,
            Hash(normalizedValue),
            supersedesRevisionId,
            excludesMachineResult,
            createdAtUtc);
    }

    private static string Hash(string value) =>
        Convert.ToHexString(
            SHA256.HashData(
                new UTF8Encoding(false, true).GetBytes(value)));
}
