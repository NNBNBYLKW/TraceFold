using System.Globalization;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed class AnalysisManualHeadPersistenceRow
{
    public int SchemaVersion { get; set; } =
        AnalysisPersistenceRowCodec.CurrentSchemaVersion;

    public Guid SpaceId { get; set; }

    public Guid AssetId { get; set; }

    public AnalysisArtifactKind ArtifactKind { get; set; }

    public AnalysisLocatorKind LocatorKind { get; set; }

    public required string LocatorData { get; set; }

    public long Revision { get; set; }

    public Guid RevisionId { get; set; }

    public required string RecordSha256 { get; set; }
}

internal sealed class AnalysisManualRevisionPersistenceRow
{
    public int SchemaVersion { get; set; } =
        AnalysisPersistenceRowCodec.CurrentSchemaVersion;

    public Guid RevisionId { get; set; }

    public Guid ScopeSpaceId { get; set; }

    public Guid ScopeAssetId { get; set; }

    public AnalysisArtifactKind ScopeKind { get; set; }

    public AnalysisLocatorKind ScopeLocatorKind { get; set; }

    public required string ScopeLocatorData { get; set; }

    public Guid TargetSpaceId { get; set; }

    public Guid TargetAssetId { get; set; }

    public required string TargetSourceSha256 { get; set; }

    public long TargetMetadataVersion { get; set; }

    public long? TargetPageOrderVersion { get; set; }

    public long TargetLifecycleVersion { get; set; }

    public AnalysisManualRevisionKind RevisionKind { get; set; }

    public long Revision { get; set; }

    public required string CanonicalValueJson { get; set; }

    public int ValueUtf8Bytes { get; set; }

    public required string ValueSha256 { get; set; }

    public Guid? SupersedesRevisionId { get; set; }

    public bool ExcludesMachineResult { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public required string RecordSha256 { get; set; }
}

internal static class AnalysisManualPersistenceRowCodec
{
    public static AnalysisManualHeadPersistenceRow EncodeHead(
        AnalysisManualHead head)
    {
        ArgumentNullException.ThrowIfNull(head);
        LocatorColumns locator =
            AnalysisPersistenceRowCodec.EncodeLocator(
                head.Scope.Locator);
        return new AnalysisManualHeadPersistenceRow
        {
            SpaceId = head.Scope.SpaceId,
            AssetId = head.Scope.AssetId,
            ArtifactKind = head.Scope.Kind,
            LocatorKind = locator.Kind,
            LocatorData = locator.Data,
            Revision = head.Revision,
            RevisionId = head.RevisionId,
            RecordSha256 = ComputeHeadSha256(head)
        };
    }

    public static AnalysisManualHead DecodeHead(
        AnalysisManualHeadPersistenceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        AnalysisPersistenceRowCodec.RequireSchema(row.SchemaVersion);
        var scope = new AnalysisManualScope(
            AnalysisPersistenceRowCodec.RequireGuid(
                row.SpaceId,
                "manualHead.SpaceId"),
            AnalysisPersistenceRowCodec.RequireGuid(
                row.AssetId,
                "manualHead.AssetId"),
            row.ArtifactKind,
            AnalysisPersistenceRowCodec.DecodeLocator(
                row.LocatorKind,
                row.LocatorData));
        var head = new AnalysisManualHead(
            scope,
            row.Revision,
            AnalysisPersistenceRowCodec.RequireGuid(
                row.RevisionId,
                "manualHead.RevisionId"));
        if (!string.Equals(
                AnalysisPersistenceRowCodec.RequireSha256(
                    row.RecordSha256,
                    "manualHead.RecordSha256"),
                ComputeHeadSha256(head),
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                "Stored manual-head hash does not match its payload.");
        }
        return head;
    }

    public static AnalysisManualRevisionPersistenceRow EncodeRevision(
        AnalysisManualRevision revision)
    {
        ArgumentNullException.ThrowIfNull(revision);
        LocatorColumns scopeLocator =
            AnalysisPersistenceRowCodec.EncodeLocator(
                revision.Scope.Locator);
        DateTimeOffset createdAtUtc =
            AnalysisPersistenceRowCodec.RequireUtc(
                revision.CreatedAtUtc,
                "manual.CreatedAtUtc");
        return new AnalysisManualRevisionPersistenceRow
        {
            RevisionId = revision.RevisionId,
            ScopeSpaceId = revision.Scope.SpaceId,
            ScopeAssetId = revision.Scope.AssetId,
            ScopeKind = revision.Scope.Kind,
            ScopeLocatorKind = scopeLocator.Kind,
            ScopeLocatorData = scopeLocator.Data,
            TargetSpaceId = revision.CreatedAgainst.SpaceId,
            TargetAssetId = revision.CreatedAgainst.AssetId,
            TargetSourceSha256 =
                revision.CreatedAgainst.SourceSha256,
            TargetMetadataVersion =
                revision.CreatedAgainst.MetadataVersion,
            TargetPageOrderVersion =
                revision.CreatedAgainst.PageOrderVersion,
            TargetLifecycleVersion =
                revision.CreatedAgainst.LifecycleVersion,
            RevisionKind = revision.Kind,
            Revision = revision.Revision,
            CanonicalValueJson = revision.CanonicalValueJson,
            ValueUtf8Bytes =
                AnalysisPersistenceRowCodec.Utf8ByteCount(
                    revision.CanonicalValueJson),
            ValueSha256 = revision.ValueSha256,
            SupersedesRevisionId = revision.SupersedesRevisionId,
            ExcludesMachineResult = revision.ExcludesMachineResult,
            CreatedAtUtc = createdAtUtc,
            RecordSha256 = ComputeRevisionSha256(revision)
        };
    }

    public static AnalysisManualRevision DecodeRevision(
        AnalysisManualRevisionPersistenceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        AnalysisPersistenceRowCodec.RequireSchema(row.SchemaVersion);
        var scope = new AnalysisManualScope(
            AnalysisPersistenceRowCodec.RequireGuid(
                row.ScopeSpaceId,
                "manual.ScopeSpaceId"),
            AnalysisPersistenceRowCodec.RequireGuid(
                row.ScopeAssetId,
                "manual.ScopeAssetId"),
            row.ScopeKind,
            AnalysisPersistenceRowCodec.DecodeLocator(
                row.ScopeLocatorKind,
                row.ScopeLocatorData));
        AnalysisTargetIdentity target = AnalysisTargetIdentity.Create(
            AnalysisPersistenceRowCodec.RequireGuid(
                row.TargetSpaceId,
                "manual.TargetSpaceId"),
            AnalysisPersistenceRowCodec.RequireGuid(
                row.TargetAssetId,
                "manual.TargetAssetId"),
            AnalysisPersistenceRowCodec.RequireSha256(
                row.TargetSourceSha256,
                "manual.TargetSourceSha256"),
            row.TargetMetadataVersion,
            row.TargetPageOrderVersion,
            row.TargetLifecycleVersion);
        string value = AnalysisCanonicalJsonPolicy.RequireCanonical(
            row.CanonicalValueJson,
            AnalysisContractCode.InvalidManualRevision);
        AnalysisPersistenceRowCodec.RequireUtf8Hash(
            value,
            row.ValueUtf8Bytes,
            row.ValueSha256,
            "manual.Value");
        AnalysisManualRevision revision =
            AnalysisManualRevision.Create(
                AnalysisPersistenceRowCodec.RequireGuid(
                    row.RevisionId,
                    "manual.RevisionId"),
                scope,
                target,
                row.RevisionKind,
                row.Revision,
                value,
                AnalysisPersistenceRowCodec.RequireOptionalGuid(
                    row.SupersedesRevisionId,
                    "manual.SupersedesRevisionId"),
                row.ExcludesMachineResult,
                AnalysisPersistenceRowCodec.RequireUtc(
                    row.CreatedAtUtc,
                    "manual.CreatedAtUtc"));
        if (!string.Equals(
                AnalysisPersistenceRowCodec.RequireSha256(
                    row.RecordSha256,
                    "manual.RecordSha256"),
                ComputeRevisionSha256(revision),
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                "Stored manual revision hash does not match its payload.");
        }
        return revision;
    }

    private static string ComputeHeadSha256(AnalysisManualHead head)
    {
        LocatorColumns locator =
            AnalysisPersistenceRowCodec.EncodeLocator(
                head.Scope.Locator);
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                Text("assetId", head.Scope.AssetId),
                Text("artifactKind", head.Scope.Kind.ToString()),
                Text("locatorData", locator.Data),
                Text("locatorKind", locator.Kind.ToString()),
                Text("revision", head.Revision),
                Text("revisionId", head.RevisionId),
                Text("spaceId", head.Scope.SpaceId)
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.manual-head-row.v1\n{canonical}");
    }

    private static string ComputeRevisionSha256(
        AnalysisManualRevision revision)
    {
        LocatorColumns scopeLocator =
            AnalysisPersistenceRowCodec.EncodeLocator(
                revision.Scope.Locator);
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                Text(
                    "canonicalValueJson",
                    revision.CanonicalValueJson),
                Text(
                    "createdAtUtc",
                    revision.CreatedAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture)),
                Text(
                    "createdAgainstAssetId",
                    revision.CreatedAgainst.AssetId),
                Text(
                    "createdAgainstLifecycleVersion",
                    revision.CreatedAgainst.LifecycleVersion),
                Text(
                    "createdAgainstMetadataVersion",
                    revision.CreatedAgainst.MetadataVersion),
                Text(
                    "createdAgainstPageOrderVersion",
                    revision.CreatedAgainst.PageOrderVersion),
                Text(
                    "createdAgainstSourceSha256",
                    revision.CreatedAgainst.SourceSha256),
                Text(
                    "createdAgainstSpaceId",
                    revision.CreatedAgainst.SpaceId),
                Text(
                    "excludesMachineResult",
                    revision.ExcludesMachineResult),
                Text("revision", revision.Revision),
                Text("revisionId", revision.RevisionId),
                Text("revisionKind", revision.Kind.ToString()),
                Text(
                    "scopeAssetId",
                    revision.Scope.AssetId),
                Text(
                    "scopeKind",
                    revision.Scope.Kind.ToString()),
                Text(
                    "scopeLocatorData",
                    scopeLocator.Data),
                Text(
                    "scopeLocatorKind",
                    scopeLocator.Kind.ToString()),
                Text("scopeSpaceId", revision.Scope.SpaceId),
                Text(
                    "supersedesRevisionId",
                    revision.SupersedesRevisionId),
                Text("valueSha256", revision.ValueSha256)
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.manual-revision-row.v1\n{canonical}");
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
        bool value) =>
        new(name, AnalysisCanonicalValue.FromBoolean(value));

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
