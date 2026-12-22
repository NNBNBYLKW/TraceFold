using System.Text;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Persistence.Analysis;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Analysis;

/// <summary>Pure literals and memory only. No clock, filesystem, registry, database or harness.</summary>
public sealed class AnalysisSpaceActivationLedgerCodecTests
{
    private const string UserScope = "tracefold-test-user";
    private const string DescriptorSha256 =
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string DifferentDescriptorSha256 =
        "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";
    private const string RegistryRawSha256 =
        "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private const string FirstRootFileId =
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string ReplacementRootFileId =
        "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private const string FirstNonce =
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string ReplacementNonce =
        "AQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static readonly SpaceId Space = new(
        Guid.Parse("10000000-0000-0000-0000-000000000001"));
    private static readonly Guid FirstEventId =
        Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly Guid SecondEventId =
        Guid.Parse("20000000-0000-0000-0000-000000000002");
    private static readonly Guid FirstClaimId =
        Guid.Parse("30000000-0000-0000-0000-000000000001");
    private static readonly Guid SecondClaimId =
        Guid.Parse("30000000-0000-0000-0000-000000000002");
    private static readonly Guid FirstProcessEpoch =
        Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid SecondProcessEpoch =
        Guid.Parse("40000000-0000-0000-0000-000000000002");
    private static readonly DateTimeOffset FirstCanonicalUtc =
        new(2026, 11, 8, 8, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SecondCanonicalUtc =
        FirstCanonicalUtc.AddMinutes(1);

    [Fact]
    public void First_append_roundtrips_canonical_bytes_and_rejects_tampered_hashes()
    {
        AnalysisSpaceActivationLedger empty =
            AnalysisSpaceActivationLedger.CreateEmpty(UserScope);
        AnalysisSpaceActivationAppendResult appended =
            AnalysisSpaceActivationLedgerCodec.Append(
                empty,
                Candidate(
                    FirstEventId,
                    FirstClaimId,
                    FirstProcessEpoch,
                    FirstRootFileId,
                    FirstCanonicalUtc,
                    FirstNonce,
                    registryGeneration: 41));

        Assert.Equal(
            AnalysisSpaceActivationAppendStatus.Appended,
            appended.Status);
        AnalysisSpaceActivationEvent first =
            Assert.IsType<AnalysisSpaceActivationEvent>(appended.Event);
        Assert.Equal(1, first.Sequence);
        Assert.Equal(FirstEventId, first.EventId);
        Assert.Equal(FirstRootFileId, first.LeaseReference.RootIdentity.FileId);

        byte[] encoded = AnalysisSpaceActivationLedgerCodec.Encode(
            appended.Ledger);
        AnalysisSpaceActivationLedger roundtrip =
            AnalysisSpaceActivationLedgerCodec.Decode(encoded, UserScope);
        Assert.Single(roundtrip.Events);
        Assert.Equal(first.EventId, roundtrip.Events[0].EventId);
        Assert.Equal(first.RecordSha256, roundtrip.Events[0].RecordSha256);
        Assert.Equal(first.LeaseReference, roundtrip.Events[0].LeaseReference);
        Assert.Equal(encoded, AnalysisSpaceActivationLedgerCodec.Encode(roundtrip));

        string json = Encoding.UTF8.GetString(encoded);
        string recordField =
            $"\"recordSha256\":\"{first.RecordSha256}\"";
        Assert.Contains(recordField, json, StringComparison.Ordinal);
        AnalysisSpaceActivationLedgerException recordFailure =
            Assert.Throws<AnalysisSpaceActivationLedgerException>(() =>
                AnalysisSpaceActivationLedgerCodec.Decode(
                    Encoding.UTF8.GetBytes(json.Replace(
                        recordField,
                        $"\"recordSha256\":\"{DifferentSha(first.RecordSha256)}\"",
                        StringComparison.Ordinal)),
                    UserScope));
        Assert.Equal("space.activation.invalid_hash", recordFailure.Code);

        string ledgerField =
            $"\"ledgerSha256\":\"{appended.Ledger.LedgerSha256}\"";
        Assert.Contains(ledgerField, json, StringComparison.Ordinal);
        AnalysisSpaceActivationLedgerException ledgerFailure =
            Assert.Throws<AnalysisSpaceActivationLedgerException>(() =>
                AnalysisSpaceActivationLedgerCodec.Decode(
                    Encoding.UTF8.GetBytes(json.Replace(
                        ledgerField,
                        $"\"ledgerSha256\":\"{DifferentSha(appended.Ledger.LedgerSha256)}\"",
                        StringComparison.Ordinal)),
                    UserScope));
        Assert.Equal("space.activation.invalid_hash", ledgerFailure.Code);
    }

    [Fact]
    public void Same_event_id_with_a_different_immutable_input_is_a_conflict()
    {
        AnalysisSpaceActivationAppendResult first = AppendFirst();
        AnalysisSpaceActivationAppendResult conflict =
            AnalysisSpaceActivationLedgerCodec.Append(
                first.Ledger,
                Candidate(
                    FirstEventId,
                    FirstClaimId,
                    FirstProcessEpoch,
                    ReplacementRootFileId,
                    FirstCanonicalUtc,
                    FirstNonce,
                    registryGeneration: 41));

        Assert.Equal(
            AnalysisSpaceActivationAppendStatus.Conflict,
            conflict.Status);
        Assert.Equal("space.activation.event_id_conflict", conflict.ReasonCode);
        Assert.Null(conflict.Event);
        Assert.Same(first.Ledger, conflict.Ledger);
    }

    [Fact]
    public void Different_descriptor_for_an_enrolled_space_is_a_conflict()
    {
        AnalysisSpaceActivationAppendResult first = AppendFirst();
        AnalysisSpaceActivationAppendResult conflict =
            AnalysisSpaceActivationLedgerCodec.Append(
                first.Ledger,
                Candidate(
                    SecondEventId,
                    SecondClaimId,
                    SecondProcessEpoch,
                    FirstRootFileId,
                    SecondCanonicalUtc,
                    ReplacementNonce,
                    registryGeneration: 42,
                    descriptorSha256: DifferentDescriptorSha256));

        Assert.Equal(
            AnalysisSpaceActivationAppendStatus.Conflict,
            conflict.Status);
        Assert.Equal("space.activation.space_conflict", conflict.ReasonCode);
        Assert.Null(conflict.Event);
        Assert.Same(first.Ledger, conflict.Ledger);
        Assert.Equal(
            DescriptorSha256,
            Assert.Single(first.Ledger.Events).DescriptorSha256);
    }

    [Fact]
    public void Same_descriptor_replays_original_event_for_new_root_and_event_id()
    {
        AnalysisSpaceActivationAppendResult first = AppendFirst();
        AnalysisSpaceActivationAppendResult replay =
            AnalysisSpaceActivationLedgerCodec.Append(
                first.Ledger,
                Candidate(
                    SecondEventId,
                    SecondClaimId,
                    SecondProcessEpoch,
                    ReplacementRootFileId,
                    SecondCanonicalUtc,
                    ReplacementNonce,
                    registryGeneration: 42));

        Assert.Equal(
            AnalysisSpaceActivationAppendStatus.Replayed,
            replay.Status);
        Assert.Same(first.Event, replay.Event);
        Assert.Same(first.Ledger, replay.Ledger);
        AnalysisSpaceActivationEvent original =
            Assert.Single(replay.Ledger.Events);
        AnalysisSpaceActivationEvent returned =
            Assert.IsType<AnalysisSpaceActivationEvent>(replay.Event);
        Assert.Equal(FirstEventId, returned.EventId);
        Assert.Equal(FirstEventId, original.EventId);
        Assert.Equal(FirstClaimId, returned.LeaseReference.ClaimId);
        Assert.Equal(
            FirstRootFileId,
            returned.LeaseReference.RootIdentity.FileId);
        Assert.Equal(first.Event!.RecordSha256, returned.RecordSha256);
    }

    [Fact]
    public void Decode_rejects_a_scope_different_from_the_callers_expected_scope()
    {
        AnalysisSpaceActivationAppendResult appended = AppendFirst();
        byte[] encoded = AnalysisSpaceActivationLedgerCodec.Encode(
            appended.Ledger);
        Assert.Equal(
            UserScope,
            AnalysisSpaceActivationLedgerCodec.Decode(encoded, UserScope).UserScope);

        AnalysisSpaceActivationLedgerException failure =
            Assert.Throws<AnalysisSpaceActivationLedgerException>(() =>
                AnalysisSpaceActivationLedgerCodec.Decode(
                    encoded,
                    "different-test-user"));

        Assert.Equal("space.activation.user_scope_mismatch", failure.Code);
    }

    private static AnalysisSpaceActivationAppendResult AppendFirst() =>
        AnalysisSpaceActivationLedgerCodec.Append(
            AnalysisSpaceActivationLedger.CreateEmpty(UserScope),
            Candidate(
                FirstEventId,
                FirstClaimId,
                FirstProcessEpoch,
                FirstRootFileId,
                FirstCanonicalUtc,
                FirstNonce,
                registryGeneration: 41));

    private static AnalysisSpaceActivationCandidate Candidate(
        Guid eventId,
        Guid claimId,
        Guid processEpoch,
        string rootFileId,
        DateTimeOffset canonicalUtc,
        string nonce,
        long registryGeneration,
        string descriptorSha256 = DescriptorSha256) =>
        new(
            eventId,
            UserScope,
            Space,
            descriptorSha256,
            new RootClaimLeaseReference(
                claimId,
                processEpoch,
                Space,
                new RootIdentity(7, rootFileId)),
            canonicalUtc,
            nonce,
            RegistryRawSha256,
            registryGeneration);

    private static string DifferentSha(string value) =>
        (value[0] == '0' ? "1" : "0") + value[1..];
}
