using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

/// <summary>
/// Pure historical replay decisions for grant creation and revocation. Inputs
/// must already come from a verified persistence read. These rules never infer
/// current authorization, compare a current generation, or create live authority.
/// </summary>
public static class AnalysisGrantReplayRules
{
    public const string CanonicalGrantSchemaIdentity =
        "tracefold.analysis.grant-replay.v1";

    /// <summary>
    /// Replays a historical create acknowledgement only when the active space,
    /// GrantId and complete canonical grant match. Request creation time and the
    /// retry's expected generation are not creation identity and are never
    /// projected back into the historical acknowledgement. A verified revoked
    /// record may source the historical values, but the returned create ACK is a
    /// separate unmarked projection and the input keeps its revoked state.
    /// </summary>
    public static AnalysisGrantCreateResult ReplayCreate(
        Guid activeSpaceId,
        AnalysisGrantCreateRequest request,
        AnalysisGrantPersistenceRecord? verifiedHistoricalRecord)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (activeSpaceId == Guid.Empty
            || verifiedHistoricalRecord is null
            || verifiedHistoricalRecord.Grant.Target.SpaceId != activeSpaceId
            || verifiedHistoricalRecord.SourceGeneration.SpaceId != activeSpaceId
            || request.Grant.Target.SpaceId != activeSpaceId
            || verifiedHistoricalRecord.Grant.GrantId != request.Grant.GrantId)
        {
            return UnknownCreate();
        }

        if (!TryComputeCanonicalGrantFingerprint(
                verifiedHistoricalRecord.Grant,
                out string historicalFingerprint)
            || !TryComputeCanonicalGrantFingerprint(
                request.Grant,
                out string requestFingerprint))
        {
            return UnknownCreate();
        }

        if (!string.Equals(
                historicalFingerprint,
                requestFingerprint,
                StringComparison.Ordinal))
        {
            return new(
                AnalysisGrantCreateStatus.Conflict,
                Record: null,
                AnalysisPersistenceCode.RequestConflict);
        }

        if (verifiedHistoricalRecord.RevokedAtUtc is null
            && verifiedHistoricalRecord.RevocationId is null)
        {
            return new(
                AnalysisGrantCreateStatus.Idempotent,
                verifiedHistoricalRecord,
                ReasonCode: null);
        }

        if (verifiedHistoricalRecord.RevokedAtUtc is not DateTimeOffset revokedAtUtc
            || verifiedHistoricalRecord.RevocationId is not Guid revocationId
            || revokedAtUtc == default
            || revokedAtUtc < verifiedHistoricalRecord.CreatedAtUtc
            || revocationId == Guid.Empty)
        {
            return UnknownCreate();
        }

        var createAck = new AnalysisGrantPersistenceRecord(
            verifiedHistoricalRecord.Grant,
            verifiedHistoricalRecord.SourceGeneration,
            verifiedHistoricalRecord.CreatedAtUtc,
            revokedAtUtc: null,
            revocationId: null);
        return new(
            AnalysisGrantCreateStatus.Idempotent,
            createAck,
            ReasonCode: null);
    }

    /// <summary>
    /// Returns the original already-revoked record only when the verified
    /// persisted request and the historical post-revoke record match the retry
    /// request and the active space. The historical grant's revocation
    /// generation is its original issuance tuple, not the ACK's next generation.
    /// A same-ID effect change is a typed revision conflict; malformed or
    /// cross-space evidence is Unknown.
    /// </summary>
    public static AnalysisGrantRevokeResult ReplayRevoke(
        Guid activeSpaceId,
        AnalysisGrantRevokeRequest request,
        AnalysisGrantRevokeRequest? verifiedPersistedRequest,
        AnalysisGrantPersistenceRecord? verifiedHistoricalRevokedGrant)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (activeSpaceId == Guid.Empty
            || verifiedPersistedRequest is null
            || verifiedHistoricalRevokedGrant is null
            || verifiedPersistedRequest.RevocationId
                != request.RevocationId
            || verifiedHistoricalRevokedGrant.Grant.Target.SpaceId
                != activeSpaceId
            || verifiedHistoricalRevokedGrant.SourceGeneration.SpaceId
                != activeSpaceId
            || !MatchesPersistedRevocation(
                verifiedPersistedRequest,
                verifiedHistoricalRevokedGrant))
        {
            return UnknownRevoke();
        }

        if (!MatchesRequest(verifiedPersistedRequest, request))
        {
            return new(
                AnalysisGrantRevokeStatus.RevisionConflict,
                Record: null,
                AnalysisPersistenceCode.RevisionConflict);
        }

        return new(
            AnalysisGrantRevokeStatus.AlreadyRevoked,
            verifiedHistoricalRevokedGrant,
            ReasonCode: null);
    }

    /// <summary>
    /// Stable canonical identity for replay comparison. It covers the complete
    /// Domain grant but deliberately excludes creation-record metadata, expected
    /// retry generation and retry observation time.
    /// </summary>
    public static string ComputeCanonicalGrantFingerprint(
        AnalysisGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(
            [
                new(
                    "authorizationRevision",
                    AnalysisCanonicalValue.FromInteger(
                        grant.AuthorizationRevision)),
                new(
                    "capabilities",
                    AnalysisCanonicalValue.FromArray(
                        grant.Capabilities.Select(value =>
                            AnalysisCanonicalValue.FromString(
                                value.ToString())))),
                new(
                    "expiresAtUtcTicks",
                    AnalysisCanonicalValue.FromInteger(
                        grant.ExpiresAtUtc.UtcDateTime.Ticks)),
                new(
                    "grantId",
                    AnalysisCanonicalValue.FromString(
                        grant.GrantId.ToString("N"))),
                new(
                    "issuedAtUtcTicks",
                    AnalysisCanonicalValue.FromInteger(
                        grant.IssuedAtUtc.UtcDateTime.Ticks)),
                new(
                    "locator",
                    AnalysisIntentCanonicalIdentity.LocatorValue(
                        grant.Locator)),
                new(
                    "revocationGeneration",
                    AnalysisCanonicalValue.FromInteger(
                        grant.RevocationGeneration)),
                new(
                    "source",
                    AnalysisCanonicalValue.FromObject(
                    [
                        new(
                            "kind",
                            AnalysisCanonicalValue.FromString(
                                grant.Source.Kind.ToString())),
                        new(
                            "revision",
                            AnalysisCanonicalValue.FromInteger(
                                grant.Source.SourceRevision)),
                        new(
                            "sourceId",
                            AnalysisCanonicalValue.FromString(
                                grant.Source.SourceId))
                    ])),
                new(
                    "target",
                    AnalysisCanonicalValue.FromObject(
                    [
                        new(
                            "assetId",
                            AnalysisCanonicalValue.FromString(
                                grant.Target.AssetId.ToString("N"))),
                        new(
                            "lifecycleVersion",
                            AnalysisCanonicalValue.FromInteger(
                                grant.Target.LifecycleVersion)),
                        new(
                            "metadataVersion",
                            AnalysisCanonicalValue.FromInteger(
                                grant.Target.MetadataVersion)),
                        new(
                            "pageOrderVersion",
                            grant.Target.PageOrderVersion is long pageOrder
                                ? AnalysisCanonicalValue.FromInteger(pageOrder)
                                : AnalysisCanonicalValue.Null),
                        new(
                            "sourceSha256",
                            AnalysisCanonicalValue.FromString(
                                grant.Target.SourceSha256)),
                        new(
                            "spaceId",
                            AnalysisCanonicalValue.FromString(
                                grant.Target.SpaceId.ToString("N")))
                    ]))
            ]));
        return AnalysisCanonicalJson.ComputeSha256(
            $"{CanonicalGrantSchemaIdentity}\n{canonical}");
    }

    private static bool MatchesPersistedRevocation(
        AnalysisGrantRevokeRequest persistedRequest,
        AnalysisGrantPersistenceRecord historical)
    {
        return historical.Grant.GrantId == persistedRequest.GrantId
            && historical.RevocationId == persistedRequest.RevocationId
            && historical.RevokedAtUtc is DateTimeOffset revokedAtUtc
            && SameInstant(revokedAtUtc, persistedRequest.RevokedAtUtc)
            && historical.Grant.AuthorizationRevision
                == persistedRequest.ExpectedAuthorizationRevision;
    }

    private static bool TryComputeCanonicalGrantFingerprint(
        AnalysisGrant grant,
        out string fingerprint)
    {
        try
        {
            fingerprint = ComputeCanonicalGrantFingerprint(grant);
            return true;
        }
        catch (Exception exception)
            when (exception is ArgumentException
                or AnalysisContractException)
        {
            fingerprint = string.Empty;
            return false;
        }
    }

    private static bool MatchesRequest(
        AnalysisGrantRevokeRequest persistedRequest,
        AnalysisGrantRevokeRequest request)
    {
        return persistedRequest.RevocationId == request.RevocationId
            && persistedRequest.GrantId == request.GrantId
            && persistedRequest.ExpectedAuthorizationRevision
                == request.ExpectedAuthorizationRevision
            && persistedRequest.ExpectedRevocationGeneration
                == request.ExpectedRevocationGeneration
            && persistedRequest.NextRevocationGeneration
                == request.NextRevocationGeneration
            && SameInstant(
                persistedRequest.RevokedAtUtc,
                request.RevokedAtUtc);
    }

    private static bool SameInstant(
        DateTimeOffset first,
        DateTimeOffset second) =>
        first.UtcDateTime.Ticks == second.UtcDateTime.Ticks;

    private static AnalysisGrantCreateResult UnknownCreate() =>
        new(
            AnalysisGrantCreateStatus.Unknown,
            Record: null,
            AnalysisPersistenceCode.Unknown);

    private static AnalysisGrantRevokeResult UnknownRevoke() =>
        new(
            AnalysisGrantRevokeStatus.Unknown,
            Record: null,
            AnalysisPersistenceCode.Unknown);
}
