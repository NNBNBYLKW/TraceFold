using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;
using Xunit;

namespace TraceFold.Media.Application.Tests.Analysis;

public sealed class AnalysisGrantReplayRulesTests
{
    private static readonly Guid SpaceId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static readonly Guid OtherSpaceId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly Guid GrantId =
        Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static readonly Guid OtherGrantId =
        Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly Guid AssetId =
        Guid.Parse("55555555-5555-5555-5555-555555555555");

    private static readonly Guid RevocationId =
        Guid.Parse("66666666-6666-6666-6666-666666666666");

    private static readonly string SourceSha256 =
        new('A', 64);

    private static readonly DateTimeOffset IssuedAtUtc =
        new(2026, 11, 8, 9, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset CreatedAtUtc =
        IssuedAtUtc.AddMinutes(1);

    private static readonly DateTimeOffset RevokedAtUtc =
        CreatedAtUtc.AddMinutes(1);

    [Fact]
    public void Create_replay_uses_canonical_values_not_request_metadata()
    {
        AnalysisGrant historicalGrant = CreateGrant(
            capabilities:
            [
                AnalysisCapability.MetadataRuleCandidates,
                AnalysisCapability.Ocr
            ]);
        AnalysisGrantPersistenceRecord historicalAck =
            CreateRecord(historicalGrant);
        AnalysisGrant retryGrant = CreateGrant(
            capabilities:
            [
                AnalysisCapability.Ocr,
                AnalysisCapability.MetadataRuleCandidates
            ]);
        var retry = new AnalysisGrantCreateRequest(
            retryGrant,
            new AnalysisGrantSourceGeneration(
                SpaceId,
                retryGrant.Source.SourceRevision,
                restoreGeneration: 99,
                retryGrant.RevocationGeneration),
            CreatedAtUtc.AddMinutes(10));

        AnalysisGrantCreateResult result =
            AnalysisGrantReplayRules.ReplayCreate(
                SpaceId,
                retry,
                historicalAck);

        Assert.Equal(AnalysisGrantCreateStatus.Idempotent, result.Status);
        Assert.Same(historicalAck, result.Record);
        Assert.Null(result.ReasonCode);
        Assert.NotSame(
            historicalGrant.Capabilities,
            retryGrant.Capabilities);
    }

    [Fact]
    public void Create_replay_projects_an_unmarked_ack_from_a_revoked_record()
    {
        AnalysisGrant historicalGrant = CreateGrant();
        var historicalGeneration =
            new AnalysisGrantSourceGeneration(
                SpaceId,
                historicalGrant.Source.SourceRevision,
                restoreGeneration: 7,
                historicalGrant.RevocationGeneration);
        var revokedHistoricalRecord =
            new AnalysisGrantPersistenceRecord(
                historicalGrant,
                historicalGeneration,
                CreatedAtUtc,
                RevokedAtUtc,
                RevocationId);
        AnalysisGrant retryGrant = CreateGrant(
            capabilities:
            [
                AnalysisCapability.MetadataRuleCandidates
            ]);
        var retry = new AnalysisGrantCreateRequest(
            retryGrant,
            new AnalysisGrantSourceGeneration(
                SpaceId,
                retryGrant.Source.SourceRevision,
                restoreGeneration: 8,
                retryGrant.RevocationGeneration),
            CreatedAtUtc.AddMinutes(5));

        AnalysisGrantCreateResult result =
            AnalysisGrantReplayRules.ReplayCreate(
                SpaceId,
                retry,
                revokedHistoricalRecord);

        Assert.Equal(AnalysisGrantCreateStatus.Idempotent, result.Status);
        Assert.NotNull(result.Record);
        Assert.NotSame(revokedHistoricalRecord, result.Record);
        Assert.Same(historicalGrant, result.Record.Grant);
        Assert.Same(
            historicalGeneration,
            result.Record.SourceGeneration);
        Assert.Equal(
            revokedHistoricalRecord.CreatedAtUtc.UtcDateTime.Ticks,
            result.Record.CreatedAtUtc.UtcDateTime.Ticks);
        Assert.Null(result.Record.RevokedAtUtc);
        Assert.Null(result.Record.RevocationId);
        Assert.Equal(RevokedAtUtc, revokedHistoricalRecord.RevokedAtUtc);
        Assert.Equal(RevocationId, revokedHistoricalRecord.RevocationId);
    }

    [Fact]
    public void Create_replay_same_id_different_grant_is_conflict()
    {
        AnalysisGrant historicalGrant = CreateGrant(
            capabilities: [AnalysisCapability.MetadataRuleCandidates]);
        AnalysisGrantPersistenceRecord historicalAck =
            CreateRecord(historicalGrant);
        AnalysisGrant changedGrant = CreateGrant(
            capabilities: [AnalysisCapability.Ocr]);
        var retry = new AnalysisGrantCreateRequest(
            changedGrant,
            new AnalysisGrantSourceGeneration(
                SpaceId,
                changedGrant.Source.SourceRevision,
                restoreGeneration: 7,
                changedGrant.RevocationGeneration),
            CreatedAtUtc.AddMinutes(5));

        AnalysisGrantCreateResult result =
            AnalysisGrantReplayRules.ReplayCreate(
                SpaceId,
                retry,
                historicalAck);

        Assert.Equal(AnalysisGrantCreateStatus.Conflict, result.Status);
        Assert.Null(result.Record);
        Assert.Equal(
            AnalysisPersistenceCode.RequestConflict,
            result.ReasonCode);
    }

    [Fact]
    public void Create_replay_cross_space_or_bad_evidence_fails_closed()
    {
        AnalysisGrant otherSpaceGrant =
            CreateGrant(spaceId: OtherSpaceId);
        AnalysisGrantPersistenceRecord historicalAck =
            CreateRecord(otherSpaceGrant);
        var retry = new AnalysisGrantCreateRequest(
            CreateGrant(spaceId: OtherSpaceId),
            new AnalysisGrantSourceGeneration(
                OtherSpaceId,
                sourceRevision: 7,
                restoreGeneration: 7,
                revocationGeneration: 0),
            CreatedAtUtc.AddMinutes(5));

        AnalysisGrantCreateResult crossSpace =
            AnalysisGrantReplayRules.ReplayCreate(
                SpaceId,
                retry,
                historicalAck);
        AnalysisGrantCreateResult missing =
            AnalysisGrantReplayRules.ReplayCreate(
                SpaceId,
                retry,
                verifiedHistoricalRecord: null);
        AnalysisGrant nonCanonicalGrant = CreateGrant(
            sourceId: new string('\uD800', 1));
        var nonCanonicalRetry = new AnalysisGrantCreateRequest(
            nonCanonicalGrant,
            new AnalysisGrantSourceGeneration(
                SpaceId,
                nonCanonicalGrant.Source.SourceRevision,
                restoreGeneration: 7,
                nonCanonicalGrant.RevocationGeneration),
            CreatedAtUtc.AddMinutes(5));
        AnalysisGrantCreateResult nonCanonical =
            AnalysisGrantReplayRules.ReplayCreate(
                SpaceId,
                nonCanonicalRetry,
                CreateRecord(CreateGrant()));

        Assert.Equal(AnalysisGrantCreateStatus.Unknown, crossSpace.Status);
        Assert.Null(crossSpace.Record);
        Assert.Equal(AnalysisPersistenceCode.Unknown, crossSpace.ReasonCode);
        Assert.Equal(AnalysisGrantCreateStatus.Unknown, missing.Status);
        Assert.Null(missing.Record);
        Assert.Equal(AnalysisGrantCreateStatus.Unknown, nonCanonical.Status);
        Assert.Null(nonCanonical.Record);
        Assert.Equal(
            AnalysisPersistenceCode.Unknown,
            nonCanonical.ReasonCode);
    }

    [Fact]
    public void Revoke_replay_matches_utc_instants_and_returns_original_record()
    {
        AnalysisGrantRevokeRequest persistedRequest =
            CreateRevokeRequest();
        AnalysisGrantPersistenceRecord historical =
            CreateRevokedRecord();
        AnalysisGrantRevokeRequest equivalentOffsetRequest =
            CreateRevokeRequest(
                revokedAtUtc:
                    RevokedAtUtc.ToOffset(TimeSpan.FromHours(1)));

        AnalysisGrantRevokeResult result =
            AnalysisGrantReplayRules.ReplayRevoke(
                SpaceId,
                equivalentOffsetRequest,
                persistedRequest,
                historical);

        Assert.Equal(AnalysisGrantRevokeStatus.AlreadyRevoked, result.Status);
        Assert.Same(historical, result.Record);
        Assert.Null(result.ReasonCode);
        Assert.Equal(0, historical.Grant.RevocationGeneration);
        Assert.Equal(1, persistedRequest.NextRevocationGeneration);
    }

    [Theory]
    [InlineData("grant-id")]
    [InlineData("authorization-revision")]
    [InlineData("generation-pair")]
    [InlineData("revoked-at")]
    public void Revoke_replay_same_id_different_effect_is_revision_conflict(
        string changedField)
    {
        AnalysisGrantRevokeRequest persistedRequest =
            CreateRevokeRequest();
        AnalysisGrantPersistenceRecord historical = CreateRevokedRecord();
        AnalysisGrantRevokeRequest changedRequest = changedField switch
        {
            "grant-id" => CreateRevokeRequest(grantId: OtherGrantId),
            "authorization-revision" =>
                CreateRevokeRequest(expectedAuthorizationRevision: 1),
            "generation-pair" => CreateRevokeRequest(
                expectedRevocationGeneration: 1,
                nextRevocationGeneration: 2),
            "revoked-at" => CreateRevokeRequest(
                revokedAtUtc: RevokedAtUtc.AddSeconds(1)),
            _ => throw new InvalidOperationException(changedField)
        };

        AnalysisGrantRevokeResult result =
            AnalysisGrantReplayRules.ReplayRevoke(
                SpaceId,
                changedRequest,
                persistedRequest,
                historical);

        Assert.Equal(
            AnalysisGrantRevokeStatus.RevisionConflict,
            result.Status);
        Assert.Null(result.Record);
        Assert.Equal(
            AnalysisPersistenceCode.RevisionConflict,
            result.ReasonCode);
    }

    [Fact]
    public void Revoke_replay_bad_association_is_unknown()
    {
        AnalysisGrantRevokeRequest retryRequest =
            CreateRevokeRequest();
        AnalysisGrantRevokeRequest persistedRequest =
            CreateRevokeRequest(revocationId: Guid.NewGuid());

        AnalysisGrantRevokeResult result =
            AnalysisGrantReplayRules.ReplayRevoke(
                SpaceId,
                retryRequest,
                persistedRequest,
                CreateRevokedRecord());
        AnalysisGrantRevokeResult badHistory =
            AnalysisGrantReplayRules.ReplayRevoke(
                SpaceId,
                retryRequest,
                CreateRevokeRequest(),
                CreateRevokedRecord(revocationId: Guid.NewGuid()));

        Assert.Equal(AnalysisGrantRevokeStatus.Unknown, result.Status);
        Assert.Null(result.Record);
        Assert.Equal(AnalysisPersistenceCode.Unknown, result.ReasonCode);
        Assert.Equal(AnalysisGrantRevokeStatus.Unknown, badHistory.Status);
        Assert.Null(badHistory.Record);
    }

    private static AnalysisGrant CreateGrant(
        Guid? grantId = null,
        Guid? spaceId = null,
        long authorizationRevision = 0,
        long revocationGeneration = 0,
        IReadOnlyList<AnalysisCapability>? capabilities = null,
        string sourceId = "selection-01")
    {
        return AnalysisGrant.Create(
            grantId ?? GrantId,
            AnalysisTargetIdentity.Create(
                spaceId ?? SpaceId,
                AssetId,
                SourceSha256,
                metadataVersion: 3,
                pageOrderVersion: 4,
                lifecycleVersion: 5),
            AnalysisWholeAssetLocator.Instance,
            capabilities
                ?? [AnalysisCapability.MetadataRuleCandidates],
            new AnalysisGrantSource(
                AnalysisGrantSourceKind.ExplicitAssetSelection,
                sourceId,
                sourceRevision: 7),
            authorizationRevision,
            IssuedAtUtc,
            IssuedAtUtc.AddHours(1),
            revocationGeneration);
    }

    private static AnalysisGrantPersistenceRecord CreateRecord(
        AnalysisGrant grant)
    {
        return new AnalysisGrantPersistenceRecord(
            grant,
            new AnalysisGrantSourceGeneration(
                grant.Target.SpaceId,
                grant.Source.SourceRevision,
                restoreGeneration: 7,
                grant.RevocationGeneration),
            CreatedAtUtc,
            revokedAtUtc: null,
            revocationId: null);
    }

    private static AnalysisGrantRevokeRequest CreateRevokeRequest(
        Guid? revocationId = null,
        Guid? grantId = null,
        long expectedAuthorizationRevision = 0,
        long expectedRevocationGeneration = 0,
        long nextRevocationGeneration = 1,
        DateTimeOffset? revokedAtUtc = null)
    {
        return new AnalysisGrantRevokeRequest(
            revocationId ?? RevocationId,
            grantId ?? GrantId,
            expectedAuthorizationRevision,
            expectedRevocationGeneration,
            nextRevocationGeneration,
            revokedAtUtc ?? RevokedAtUtc);
    }

    private static AnalysisGrantPersistenceRecord CreateRevokedRecord(
        long authorizationRevision = 0,
        long revocationGeneration = 0,
        DateTimeOffset? revokedAtUtc = null,
        Guid? revocationId = null)
    {
        AnalysisGrant grant = CreateGrant(
            authorizationRevision: authorizationRevision,
            revocationGeneration: revocationGeneration);
        return new AnalysisGrantPersistenceRecord(
            grant,
            new AnalysisGrantSourceGeneration(
                SpaceId,
                grant.Source.SourceRevision,
                restoreGeneration: 7,
                grant.RevocationGeneration),
            CreatedAtUtc,
            revokedAtUtc ?? RevokedAtUtc,
            revocationId ?? RevocationId);
    }
}
