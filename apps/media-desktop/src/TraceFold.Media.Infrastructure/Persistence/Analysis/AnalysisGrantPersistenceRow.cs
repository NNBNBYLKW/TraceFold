using System.Globalization;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

internal sealed class AnalysisSourceGenerationPersistenceRow
{
    public int SchemaVersion { get; set; } =
        AnalysisPersistenceRowCodec.CurrentSchemaVersion;

    public Guid SpaceId { get; set; }

    public long SourceRevision { get; set; }

    public long RestoreGeneration { get; set; }

    public long RevocationGeneration { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public required string RecordSha256 { get; set; }
}

internal sealed record AnalysisSourceGenerationPersistenceData(
    AnalysisGrantSourceGeneration Generation,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Standalone row shape for the future existing-context EF mapping. It is not
/// registered in MediaDesktopDbContext or any migration.
/// </summary>
internal sealed class AnalysisGrantPersistenceRow
{
    public int SchemaVersion { get; set; } =
        AnalysisPersistenceRowCodec.CurrentSchemaVersion;

    public Guid GrantId { get; set; }

    public Guid SpaceId { get; set; }

    public Guid AssetId { get; set; }

    public required string SourceSha256 { get; set; }

    public long MetadataVersion { get; set; }

    public long? PageOrderVersion { get; set; }

    public long LifecycleVersion { get; set; }

    public AnalysisLocatorKind LocatorKind { get; set; }

    public required string LocatorData { get; set; }

    public required string Capabilities { get; set; }

    public AnalysisGrantSourceKind GrantSourceKind { get; set; }

    public required string GrantSourceId { get; set; }

    public long SourceRevision { get; set; }

    public long AuthorizationRevision { get; set; }

    public long RestoreGeneration { get; set; }

    public long RevocationGeneration { get; set; }

    public DateTimeOffset IssuedAtUtc { get; set; }

    public DateTimeOffset ExpiresAtUtc { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset? RevokedAtUtc { get; set; }

    public Guid? RevocationId { get; set; }

    public required string RecordSha256 { get; set; }
}

internal static class AnalysisGrantPersistenceRowCodec
{
    public static AnalysisSourceGenerationPersistenceRow
        EncodeGeneration(
            AnalysisGrantSourceGeneration generation,
            DateTimeOffset updatedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(generation);
        DateTimeOffset updated =
            AnalysisPersistenceRowCodec.RequireUtc(
                updatedAtUtc,
                "sourceGeneration.UpdatedAtUtc");
        return new AnalysisSourceGenerationPersistenceRow
        {
            SpaceId = generation.SpaceId,
            SourceRevision = generation.SourceRevision,
            RestoreGeneration = generation.RestoreGeneration,
            RevocationGeneration = generation.RevocationGeneration,
            UpdatedAtUtc = updated,
            RecordSha256 = ComputeGenerationSha256(
                generation,
                updated)
        };
    }

    public static AnalysisSourceGenerationPersistenceData
        DecodeGeneration(AnalysisSourceGenerationPersistenceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        AnalysisPersistenceRowCodec.RequireSchema(row.SchemaVersion);
        var generation = new AnalysisGrantSourceGeneration(
            AnalysisPersistenceRowCodec.RequireGuid(
                row.SpaceId,
                "sourceGeneration.SpaceId"),
            row.SourceRevision,
            row.RestoreGeneration,
            row.RevocationGeneration);
        DateTimeOffset updatedAt =
            AnalysisPersistenceRowCodec.RequireUtc(
                row.UpdatedAtUtc,
                "sourceGeneration.UpdatedAtUtc");
        if (!string.Equals(
                AnalysisPersistenceRowCodec.RequireSha256(
                    row.RecordSha256,
                    "sourceGeneration.RecordSha256"),
                ComputeGenerationSha256(generation, updatedAt),
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                "Stored source-generation hash does not match.");
        }
        return new(generation, updatedAt);
    }

    public static AnalysisGrantPersistenceRow Encode(
        AnalysisGrantPersistenceRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        LocatorColumns locator =
            AnalysisPersistenceRowCodec.EncodeLocator(
                record.Grant.Locator);
        DateTimeOffset issuedAtUtc =
            AnalysisPersistenceRowCodec.RequireUtc(
                record.Grant.IssuedAtUtc,
                "grant.IssuedAtUtc");
        DateTimeOffset expiresAtUtc =
            AnalysisPersistenceRowCodec.RequireUtc(
                record.Grant.ExpiresAtUtc,
                "grant.ExpiresAtUtc");
        DateTimeOffset createdAtUtc =
            AnalysisPersistenceRowCodec.RequireUtc(
                record.CreatedAtUtc,
                "grant.CreatedAtUtc");
        DateTimeOffset? revokedAtUtc =
            AnalysisPersistenceRowCodec.RequireOptionalUtc(
                record.RevokedAtUtc,
                "grant.RevokedAtUtc");
        return new AnalysisGrantPersistenceRow
        {
            GrantId = record.Grant.GrantId,
            SpaceId = record.Grant.Target.SpaceId,
            AssetId = record.Grant.Target.AssetId,
            SourceSha256 = record.Grant.Target.SourceSha256,
            MetadataVersion = record.Grant.Target.MetadataVersion,
            PageOrderVersion = record.Grant.Target.PageOrderVersion,
            LifecycleVersion = record.Grant.Target.LifecycleVersion,
            LocatorKind = locator.Kind,
            LocatorData = locator.Data,
            Capabilities =
                AnalysisPersistenceRowCodec.EncodeCapabilities(
                    record.Grant.Capabilities),
            GrantSourceKind = record.Grant.Source.Kind,
            GrantSourceId = record.Grant.Source.SourceId,
            SourceRevision =
                record.SourceGeneration.SourceRevision,
            AuthorizationRevision =
                record.Grant.AuthorizationRevision,
            RestoreGeneration =
                record.SourceGeneration.RestoreGeneration,
            RevocationGeneration =
                record.SourceGeneration.RevocationGeneration,
            IssuedAtUtc = issuedAtUtc,
            ExpiresAtUtc = expiresAtUtc,
            CreatedAtUtc = createdAtUtc,
            RevokedAtUtc = revokedAtUtc,
            RevocationId = record.RevocationId,
            RecordSha256 = ComputeRecordSha256(record)
        };
    }

    public static AnalysisGrantPersistenceRecord Decode(
        AnalysisGrantPersistenceRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        AnalysisPersistenceRowCodec.RequireSchema(row.SchemaVersion);
        string sourceSha256 = AnalysisPersistenceRowCodec.RequireSha256(
            row.SourceSha256,
            "grant.SourceSha256");
        string recordSha256 = AnalysisPersistenceRowCodec.RequireSha256(
            row.RecordSha256,
            "grant.RecordSha256");
        AnalysisTargetIdentity target = AnalysisTargetIdentity.Create(
            AnalysisPersistenceRowCodec.RequireGuid(
                row.SpaceId,
                "grant.SpaceId"),
            AnalysisPersistenceRowCodec.RequireGuid(
                row.AssetId,
                "grant.AssetId"),
            sourceSha256,
            row.MetadataVersion,
            row.PageOrderVersion,
            row.LifecycleVersion);
        AnalysisLocator locator =
            AnalysisPersistenceRowCodec.DecodeLocator(
                row.LocatorKind,
                row.LocatorData);
        IReadOnlyList<AnalysisCapability> capabilities =
            AnalysisPersistenceRowCodec.DecodeCapabilities(
                row.Capabilities);
        var source = new AnalysisGrantSource(
            row.GrantSourceKind,
            row.GrantSourceId,
            row.SourceRevision);
        AnalysisGrant grant = AnalysisGrant.Create(
            AnalysisPersistenceRowCodec.RequireGuid(
                row.GrantId,
                "grant.GrantId"),
            target,
            locator,
            capabilities,
            source,
            row.AuthorizationRevision,
            AnalysisPersistenceRowCodec.RequireUtc(
                row.IssuedAtUtc,
                "grant.IssuedAtUtc"),
            AnalysisPersistenceRowCodec.RequireUtc(
                row.ExpiresAtUtc,
                "grant.ExpiresAtUtc"),
            row.RevocationGeneration);
        var generation = new AnalysisGrantSourceGeneration(
            target.SpaceId,
            row.SourceRevision,
            row.RestoreGeneration,
            row.RevocationGeneration);
        var record = new AnalysisGrantPersistenceRecord(
            grant,
            generation,
            AnalysisPersistenceRowCodec.RequireUtc(
                row.CreatedAtUtc,
                "grant.CreatedAtUtc"),
            AnalysisPersistenceRowCodec.RequireOptionalUtc(
                row.RevokedAtUtc,
                "grant.RevokedAtUtc"),
            AnalysisPersistenceRowCodec.RequireOptionalGuid(
                row.RevocationId,
                "grant.RevocationId"));
        if (!string.Equals(
                recordSha256,
                ComputeRecordSha256(record),
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                "Stored grant record hash does not match its payload.");
        }
        return record;
    }

    private static string ComputeRecordSha256(
        AnalysisGrantPersistenceRecord record)
    {
        LocatorColumns locator =
            AnalysisPersistenceRowCodec.EncodeLocator(
                record.Grant.Locator);
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                Text("assetId", record.Grant.Target.AssetId),
                Text(
                    "authorizationRevision",
                    record.Grant.AuthorizationRevision),
                Text(
                    "capabilities",
                    string.Join(
                        ',',
                        record.Grant.Capabilities.Select(
                            value => value.ToString()))),
                Text(
                    "createdAtUtc",
                    record.CreatedAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture)),
                Text(
                    "expiresAtUtc",
                    record.Grant.ExpiresAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture)),
                Text("grantId", record.Grant.GrantId),
                Text(
                    "grantSourceId",
                    record.Grant.Source.SourceId),
                Text(
                    "grantSourceKind",
                    record.Grant.Source.Kind.ToString()),
                Text(
                    "issuedAtUtc",
                    record.Grant.IssuedAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture)),
                Text(
                    "lifecycleVersion",
                    record.Grant.Target.LifecycleVersion),
                Text(
                    "locatorKind",
                    locator.Kind.ToString()),
                Text("locatorData", locator.Data),
                Text(
                    "metadataVersion",
                    record.Grant.Target.MetadataVersion),
                Text(
                    "pageOrderVersion",
                    record.Grant.Target.PageOrderVersion),
                Text(
                    "restoreGeneration",
                    record.SourceGeneration.RestoreGeneration),
                Text(
                    "revocationGeneration",
                    record.SourceGeneration.RevocationGeneration),
                Text(
                    "revokedAtUtc",
                    record.RevokedAtUtc?.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture)),
                Text(
                    "revocationId",
                    record.RevocationId),
                Text(
                    "sourceRevision",
                    record.SourceGeneration.SourceRevision),
                Text(
                    "sourceSha256",
                    record.Grant.Target.SourceSha256),
                Text("spaceId", record.Grant.Target.SpaceId)
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.grant-row.v1\n{canonical}");
    }

    private static string ComputeGenerationSha256(
        AnalysisGrantSourceGeneration generation,
        DateTimeOffset updatedAtUtc)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                Text(
                    "restoreGeneration",
                    generation.RestoreGeneration),
                Text(
                    "revocationGeneration",
                    generation.RevocationGeneration),
                Text("sourceRevision", generation.SourceRevision),
                Text("spaceId", generation.SpaceId),
                Text(
                    "updatedAtUtc",
                    updatedAtUtc.ToUniversalTime().ToString(
                        "O",
                        CultureInfo.InvariantCulture))
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.source-generation-row.v1\n{canonical}");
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
