using System.Globalization;
using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Infrastructure.Persistence.Analysis;

/// <summary>
/// Immutable first-successful-revocation acknowledgement. The row is
/// historical data and does not grant or restore live authority.
/// </summary>
internal sealed class AnalysisGrantRevokeAckPersistenceRow
{
    public int SchemaVersion { get; set; } =
        AnalysisPersistenceRowCodec.CurrentSchemaVersion;

    public Guid SpaceId { get; set; }

    public Guid RevocationId { get; set; }

    public Guid GrantId { get; set; }

    public long ExpectedAuthorizationRevision { get; set; }

    public Guid ExpectedSpaceId { get; set; }

    public long ExpectedSourceRevision { get; set; }

    public long ExpectedRestoreGeneration { get; set; }

    public long ExpectedRevocationGeneration { get; set; }

    public Guid NextSpaceId { get; set; }

    public long NextSourceRevision { get; set; }

    public long NextRestoreGeneration { get; set; }

    public long NextRevocationGeneration { get; set; }

    public DateTimeOffset RevokedAtUtc { get; set; }

    public required string PostGrantRecordSha256 { get; set; }

    public required string RecordSha256 { get; set; }
}

internal sealed record AnalysisGrantRevokeAckPersistenceData(
    AnalysisGrantRevokeRequest Request,
    AnalysisGrantSourceGeneration ExpectedGeneration,
    AnalysisGrantSourceGeneration NextGeneration,
    AnalysisGrantPersistenceRecord PostRevokedGrant,
    string RecordSha256);

internal static class AnalysisGrantRevokeAckPersistenceRowCodec
{
    public static AnalysisGrantRevokeAckPersistenceRow Encode(
        AnalysisGrantRevokeRequest request,
        AnalysisGrantSourceGeneration expectedGeneration,
        AnalysisGrantSourceGeneration nextGeneration,
        AnalysisGrantPersistenceRow postRevokedGrantRow)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(expectedGeneration);
        ArgumentNullException.ThrowIfNull(nextGeneration);
        ArgumentNullException.ThrowIfNull(postRevokedGrantRow);
        AnalysisGrantPersistenceRecord postRevokedGrant =
            AnalysisGrantPersistenceRowCodec.Decode(
                postRevokedGrantRow);
        AnalysisGrantRevokeAckPersistenceRow row =
            Normalize(
                request,
                expectedGeneration,
                nextGeneration,
                postRevokedGrant,
                postRevokedGrantRow.RecordSha256);
        row.RecordSha256 = ComputeRecordSha256(row);
        return row;
    }

    public static AnalysisGrantRevokeAckPersistenceData Decode(
        AnalysisGrantRevokeAckPersistenceRow row,
        AnalysisGrantPersistenceRow postRevokedGrantRow)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(postRevokedGrantRow);
        AnalysisPersistenceRowCodec.RequireSchema(row.SchemaVersion);
        AnalysisGrantRevokeRequest request;
        try
        {
            request = new AnalysisGrantRevokeRequest(
                AnalysisPersistenceRowCodec.RequireGuid(
                    row.RevocationId,
                    "grantRevoke.RevocationId"),
                AnalysisPersistenceRowCodec.RequireGuid(
                    row.GrantId,
                    "grantRevoke.GrantId"),
                row.ExpectedAuthorizationRevision,
                row.ExpectedRevocationGeneration,
                row.NextRevocationGeneration,
                AnalysisPersistenceRowCodec.RequireUtc(
                    row.RevokedAtUtc,
                    "grantRevoke.RevokedAtUtc"));
        }
        catch (AnalysisContractException)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Stored grant revoke fields violate the request contract.");
        }

        AnalysisGrantSourceGeneration expected;
        AnalysisGrantSourceGeneration next;
        try
        {
            expected = new AnalysisGrantSourceGeneration(
                AnalysisPersistenceRowCodec.RequireGuid(
                    row.ExpectedSpaceId,
                    "grantRevoke.ExpectedSpaceId"),
                row.ExpectedSourceRevision,
                row.ExpectedRestoreGeneration,
                row.ExpectedRevocationGeneration);
            next = new AnalysisGrantSourceGeneration(
                AnalysisPersistenceRowCodec.RequireGuid(
                    row.NextSpaceId,
                    "grantRevoke.NextSpaceId"),
                row.NextSourceRevision,
                row.NextRestoreGeneration,
                row.NextRevocationGeneration);
            Guid spaceId = AnalysisPersistenceRowCodec.RequireGuid(
                row.SpaceId,
                "grantRevoke.SpaceId");
            if (expected.SpaceId != spaceId
                || next.SpaceId != spaceId)
            {
                throw AnalysisPersistenceRowCodec.InvalidIdentityFailure(
                    "Stored grant revoke space partition does not match its generations.");
            }
        }
        catch (AnalysisContractException)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Stored grant revoke generation fields are invalid.");
        }

        AnalysisGrantPersistenceRecord postRevokedGrant =
            AnalysisGrantPersistenceRowCodec.Decode(
                postRevokedGrantRow);
        string storedPostGrantRecordSha256 =
            AnalysisPersistenceRowCodec.RequireSha256(
                row.PostGrantRecordSha256,
                "grantRevoke.PostGrantRecordSha256");
        string actualPostGrantRecordSha256 =
            AnalysisPersistenceRowCodec.RequireSha256(
                postRevokedGrantRow.RecordSha256,
                "grantRevoke.actualPostGrantRecordSha256");
        if (!string.Equals(
                storedPostGrantRecordSha256,
                actualPostGrantRecordSha256,
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                "Stored post-grant hash does not match the actual grant row.");
        }
        AnalysisGrantRevokeAckPersistenceRow normalized =
            Normalize(
                request,
                expected,
                next,
                postRevokedGrant,
                storedPostGrantRecordSha256);
        string storedHash =
            AnalysisPersistenceRowCodec.RequireSha256(
                row.RecordSha256,
                "grantRevoke.RecordSha256");
        if (!string.Equals(
                storedHash,
                ComputeRecordSha256(normalized),
                StringComparison.Ordinal))
        {
            throw AnalysisPersistenceRowCodec.InvalidHashFailure(
                "Stored grant revoke acknowledgement hash does not match.");
        }
        normalized.RecordSha256 = storedHash;
        return new AnalysisGrantRevokeAckPersistenceData(
            request,
            expected,
            next,
            postRevokedGrant,
            storedHash);
    }

    private static AnalysisGrantRevokeAckPersistenceRow Normalize(
        AnalysisGrantRevokeRequest request,
        AnalysisGrantSourceGeneration expected,
        AnalysisGrantSourceGeneration next,
        AnalysisGrantPersistenceRecord postRevokedGrant,
        string postGrantRecordSha256)
    {
        Guid spaceId = AnalysisPersistenceRowCodec.RequireGuid(
            expected.SpaceId,
            "grantRevoke.SpaceId");
        if (next.SpaceId != spaceId
            || request.GrantId != postRevokedGrant.Grant.GrantId
            || postRevokedGrant.Grant.Target.SpaceId != spaceId
            || postRevokedGrant.Grant.AuthorizationRevision
                != request.ExpectedAuthorizationRevision
            || expected.SourceRevision != next.SourceRevision
            || expected.RestoreGeneration != next.RestoreGeneration
            || expected.RevocationGeneration
                != request.ExpectedRevocationGeneration
            || next.RevocationGeneration
                != request.NextRevocationGeneration
            || expected.RevocationGeneration == long.MaxValue
            || next.RevocationGeneration
                != expected.RevocationGeneration + 1
            || postRevokedGrant.RevocationId
                != request.RevocationId
            || postRevokedGrant.RevokedAtUtc is not
                DateTimeOffset revokedAtUtc
            || revokedAtUtc.UtcTicks
                != request.RevokedAtUtc.UtcTicks)
        {
            throw AnalysisPersistenceRowCodec.Invalid(
                "Grant revoke acknowledgement does not match its post-revoked grant.");
        }

        return new AnalysisGrantRevokeAckPersistenceRow
        {
            SpaceId = spaceId,
            RevocationId = request.RevocationId,
            GrantId = request.GrantId,
            ExpectedAuthorizationRevision =
                request.ExpectedAuthorizationRevision,
            ExpectedSpaceId = expected.SpaceId,
            ExpectedSourceRevision = expected.SourceRevision,
            ExpectedRestoreGeneration = expected.RestoreGeneration,
            ExpectedRevocationGeneration =
                expected.RevocationGeneration,
            NextSpaceId = next.SpaceId,
            NextSourceRevision = next.SourceRevision,
            NextRestoreGeneration = next.RestoreGeneration,
            NextRevocationGeneration = next.RevocationGeneration,
            RevokedAtUtc =
                AnalysisPersistenceRowCodec.RequireUtc(
                    request.RevokedAtUtc,
                    "grantRevoke.RevokedAtUtc"),
            PostGrantRecordSha256 =
                AnalysisPersistenceRowCodec.RequireSha256(
                    postGrantRecordSha256,
                    "grantRevoke.PostGrantRecordSha256"),
            RecordSha256 = string.Empty
        };
    }

    private static string ComputeRecordSha256(
        AnalysisGrantRevokeAckPersistenceRow row)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                Text(
                    "expectedAuthorizationRevision",
                    row.ExpectedAuthorizationRevision),
                Text("expectedRestoreGeneration", row.ExpectedRestoreGeneration),
                Text(
                    "expectedRevocationGeneration",
                    row.ExpectedRevocationGeneration),
                Text("expectedSourceRevision", row.ExpectedSourceRevision),
                Text("expectedSpaceId", row.ExpectedSpaceId),
                Text("grantId", row.GrantId),
                Text("nextRestoreGeneration", row.NextRestoreGeneration),
                Text(
                    "nextRevocationGeneration",
                    row.NextRevocationGeneration),
                Text("nextSourceRevision", row.NextSourceRevision),
                Text("nextSpaceId", row.NextSpaceId),
                Text(
                    "postGrantRecordSha256",
                    row.PostGrantRecordSha256),
                Text(
                    "revokedAtUtc",
                    Utc(row.RevokedAtUtc)),
                Text("revocationId", row.RevocationId),
                Text("schemaVersion", row.SchemaVersion),
                Text("spaceId", row.SpaceId)
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.grant-revoke-ack.v1\n{canonical}");
    }

    private static string Utc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString(
            "O",
            CultureInfo.InvariantCulture);

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        string value) =>
        new(name, AnalysisCanonicalValue.FromString(value));

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        Guid value) =>
        Text(name, value.ToString("N"));

    private static KeyValuePair<string, AnalysisCanonicalValue> Text(
        string name,
        long value) =>
        new(name, AnalysisCanonicalValue.FromInteger(value));
}
