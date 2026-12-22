using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>Literal/in-memory envelope tests only. No OS scope, files or discovery I/O.</summary>
public sealed class WriterCoordinationEnvelopeCodecTests
{
    [Fact]
    public void Construction_bad_paths_and_explicit_precancel_do_not_enter_the_control_plane()
    {
        var resolver = new NeverResolve();
        var coordinator = new JsonRootClaimCoordinator(new SpaceRegistryLocation(@"T:\literal-namespace", Scope), resolver, Id(9));
        Assert.Throws<ArgumentException>(() =>
        {
            _ = coordinator.BeginLegacyAsync(["relative"], TestContext.Current.CancellationToken);
        });
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
        {
            _ = coordinator.BeginLegacyAsync([@"T:\literal-root"], canceled.Token);
        });
        Assert.False(resolver.Called);
    }

    [Fact]
    public void Control_only_roundtrip_is_not_an_initialized_catalog_or_descriptor_authority()
    {
        var document = new SpaceRegistryDocument(Scope, 0, WriterCatalogState.NotInitialized, [], []);
        byte[] raw = SpaceRegistryCodec.Serialize(document);
        SpaceRegistryDocument read = SpaceRegistryCodec.Deserialize(raw);
        Assert.Equal(WriterCatalogState.NotInitialized, read.CatalogState);
        Assert.Empty(read.Ownerships);
        Assert.Empty(read.WriterSessions);
        Assert.DoesNotContain("displayName", Encoding.UTF8.GetString(raw));
        Assert.DoesNotContain("layoutKind", Encoding.UTF8.GetString(raw));
        Assert.Equal(2, SpaceRegistryDocument.SchemaVersion);
        Assert.Equal(1, SpaceDescriptorContract.SchemaVersion);
        Assert.Equal(1, SpaceDescriptorContract.WriterProtocolVersion);
    }

    [Fact]
    public void Legacy_roots_revision_epoch_and_uncertainty_survive_without_a_fake_space_id()
    {
        WriterSessionRegistration writer = Legacy(WriterSessionState.CrashedUnconfirmed);
        var document = new SpaceRegistryDocument(Scope, 7, WriterCatalogState.NotInitialized, [], [writer]);
        SpaceRegistryDocument read = SpaceRegistryCodec.Deserialize(SpaceRegistryCodec.Serialize(document));
        WriterSessionRegistration copied = Assert.Single(read.WriterSessions);
        Assert.Equal(writer.Reference, copied.Reference);
        Assert.Null(copied.Reference.ManagedSpaceId);
        Assert.Equal(WriterSessionState.CrashedUnconfirmed, copied.State);
        Assert.Equal(3, copied.Revision);
        Assert.Equal(Identity, Assert.Single(copied.Roots).AnchorIdentity);
        Assert.Empty(read.LiveClaims);
    }

    [Fact]
    public void Creating_can_be_durable_before_any_target_identity_descriptor_or_ownership()
    {
        var creating = new WriterSessionRegistration(WriterSessionReference.ForManaged(new SpaceId(Id(4)), Id(5), Id(6)),
            WriterSessionState.Active, WriterRegistrationPhase.Creating, 1, 2,
            [new WriterRootRegistration(@"T:\literal-parent", Identity, ["fresh-leaf"])]);
        var document = new SpaceRegistryDocument(Scope, 1, WriterCatalogState.Initialized, [], [creating]);
        SpaceRegistryDocument read = SpaceRegistryCodec.Deserialize(SpaceRegistryCodec.Serialize(document));
        Assert.Empty(read.Ownerships);
        Assert.Empty(read.LiveClaims);
        Assert.Equal(WriterRegistrationPhase.Creating, Assert.Single(read.WriterSessions).Phase);
        Assert.True(Assert.Single(Assert.Single(read.WriterSessions).Roots).IsProspective);
        // Runtime creation/promotion is deliberately NOT exercised or proved here.
    }

    [Fact]
    public void Managed_claims_are_a_projection_and_release_does_not_remove_persistent_ownership()
    {
        var owner = new SpaceRootRegistration(new SpaceId(Id(4)), @"T:\literal-space", Identity, new string('A', 64));
        var claim = new RootClaimLeaseReference(Id(6), Id(5), owner.SpaceId, Identity);
        var document = new SpaceRegistryDocument(Scope, 1, [owner], [claim]);
        string json = Encoding.UTF8.GetString(SpaceRegistryCodec.Serialize(document));
        Assert.Contains("writerSessions", json);
        Assert.DoesNotContain("liveClaims", json);
        SpaceRegistryDocument read = SpaceRegistryCodec.Deserialize(Encoding.UTF8.GetBytes(json));
        Assert.Equal(claim, Assert.Single(read.LiveClaims));
        WriterSessionRegistration compatible = Assert.Single(read.WriterSessions);
        Assert.Equal(WriterRegistrationPhase.Registered, compatible.Phase);
        Assert.False(Assert.Single(compatible.Roots).IsProspective);
        SpaceRegistryDocument released = document.WithLiveClaims([]);
        Assert.Equal(owner, Assert.Single(released.Ownerships));
        Assert.Empty(released.WriterSessions);
        Assert.Equal(2, released.Generation);
    }

    [Theory]
    [InlineData("extra-existing")]
    [InlineData("extra-prospective")]
    [InlineData("only-prospective")]
    [InlineData("initializing")]
    public void Header1_constructor_and_codec_cannot_silently_discard_unrepresentable_reservations(string shape)
    {
        var first = new WriterRootRegistration(@"T:\literal-space", Identity, []);
        var second = new WriterRootRegistration(@"T:\literal-second", SecondIdentity, []);
        var prospective = new WriterRootRegistration(@"T:\literal-parent", Identity, ["future"]);
        WriterRootRegistration[] roots = shape switch
        {
            "extra-existing" => [first, second],
            "extra-prospective" => [first, prospective],
            "only-prospective" => [prospective],
            _ => [first]
        };
        WriterRegistrationPhase phase = shape == "initializing"
            ? WriterRegistrationPhase.Initializing : WriterRegistrationPhase.Registered;
        Assert.Throws<ArgumentException>(() => new WriterSessionRegistration(
            WriterSessionReference.ForManaged(new SpaceId(Id(4)), Id(5), Id(6)),
            WriterSessionState.Active, phase, 1, 1, roots));

        // Two valid disjoint ownership references, but only A has a valid v1 lease
        // reference. Mutate the raw envelope so constructor validation is not
        // merely a property of the normal producer/serializer.
        JsonNode node = JsonNode.Parse(SpaceRegistryCodec.Serialize(CompatibleTwoOwners()))!;
        JsonNode writer = node["writerSessions"]![0]!;
        JsonArray rawRoots = writer["roots"]!.AsArray();
        if (shape == "initializing") writer["phase"] = "Initializing";
        else if (shape == "only-prospective") rawRoots[0]!["components"] = new JsonArray(JsonValue.Create("future"));
        else
        {
            JsonNode extra = rawRoots[0]!.DeepClone();
            extra["anchorPath"] = @"T:\literal-second";
            extra["fileId"] = SecondIdentity.FileId;
            if (shape == "extra-prospective") extra["components"] = new JsonArray(JsonValue.Create("future"));
            rawRoots.Add(extra);
        }
        Assert.Throws<InvalidDataException>(() => SpaceRegistryCodec.Deserialize(JsonSerializer.SerializeToUtf8Bytes(node)));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"schemaVersion\":1,\"writerProtocolVersion\":1}")]
    public void Missing_or_old_protocol_is_never_defaulted_or_auto_migrated(string json)
    {
        Assert.Throws<InvalidDataException>(() => SpaceRegistryCodec.Deserialize(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void Unknown_and_duplicate_fields_and_numeric_enum_spelling_are_rejected()
    {
        string valid = Encoding.UTF8.GetString(SpaceRegistryCodec.Serialize(
            new SpaceRegistryDocument(Scope, 0, WriterCatalogState.NotInitialized, [], [Legacy(WriterSessionState.Active)])));
        Assert.Throws<InvalidDataException>(() => SpaceRegistryCodec.Deserialize(
            Encoding.UTF8.GetBytes(valid.Replace("\"generation\":0", "\"generation\":0,\"generation\":0", StringComparison.Ordinal))));
        Assert.Throws<InvalidDataException>(() => SpaceRegistryCodec.Deserialize(
            Encoding.UTF8.GetBytes(valid.Replace("\"generation\":0", "\"generation\":0,\"privateDescriptor\":{}", StringComparison.Ordinal))));
        Assert.Throws<InvalidDataException>(() => SpaceRegistryCodec.Deserialize(
            Encoding.UTF8.GetBytes(valid.Replace("\"NotInitialized\"", "\"1\"", StringComparison.Ordinal))));
    }

    [Fact]
    public void Work_purpose_and_nonce_roundtrip_but_do_not_make_a_header1_external_root_compatible()
    {
        SpaceRegistryDocument baseline = CompatibleTwoOwners();
        WriterSessionReference reference = Assert.Single(baseline.WriterSessions).Reference;
        var session = new WriterSessionRegistration(reference, WriterSessionState.Active, WriterRegistrationPhase.Registered, 2, 2,
            [new WriterRootRegistration(@"T:\literal-space", Identity, []),
             new WriterRootRegistration(@"T:\.tracefold-restore-" + Id(9).ToString("N"),
                new RootIdentity(7, "00000000000000000000000000000003"), [], WriterRootPurpose.ManagedRestoreStaging, Id(9))]);
        var document = new SpaceRegistryDocument(Scope, 2, WriterCatalogState.Initialized, baseline.Ownerships, [session]);
        WriterRootRegistration work = SpaceRegistryCodec.Deserialize(SpaceRegistryCodec.Serialize(document)).WriterSessions[0].Roots[1];
        Assert.Equal(WriterRootPurpose.ManagedRestoreStaging, work.Purpose);
        Assert.Equal(Id(9), work.OperationId);
        Assert.Throws<ArgumentException>(() => new WriterSessionRegistration(reference, WriterSessionState.Active,
            WriterRegistrationPhase.Registered, 2, 1, session.Roots));
        Assert.Throws<ArgumentException>(() => new WriterRootRegistration(@"T:\literal-work", SecondIdentity, [],
            WriterRootPurpose.ManagedRestoreStaging));
    }

    [Fact]
    public void Known_old_schema2_root_shape_is_general_without_ignoring_unknown_fields()
    {
        JsonNode node = JsonNode.Parse(SpaceRegistryCodec.Serialize(CompatibleTwoOwners()))!;
        JsonObject root = node["writerSessions"]![0]!["roots"]![0]!.AsObject();
        Assert.True(root.Remove("purpose"));
        Assert.True(root.Remove("operationId"));
        WriterRootRegistration read = SpaceRegistryCodec.Deserialize(JsonSerializer.SerializeToUtf8Bytes(node)).WriterSessions[0].Roots[0];
        Assert.Equal(WriterRootPurpose.General, read.Purpose);
        Assert.Equal(Guid.Empty, read.OperationId);
        root["unknownRoleGrant"] = true;
        Assert.Throws<InvalidDataException>(() => SpaceRegistryCodec.Deserialize(JsonSerializer.SerializeToUtf8Bytes(node)));
    }

    [Fact]
    public void Backup_origin_is_physical_reference_metadata_and_required_for_that_purpose()
    {
        var parent = new RootIdentity(7, "00000000000000000000000000000005");
        var root = new WriterRootRegistration(@"T:\dest", parent, [".tracefold-backup-" + Id(10).ToString("N")],
            WriterRootPurpose.LegacyBackupDestination, Id(10), @"T:\dest", parent);
        var session = new WriterSessionRegistration(WriterSessionReference.ForLegacy(new LegacyOwnerInstanceId(Id(1)), Id(2), Id(3)),
            WriterSessionState.Active, WriterRegistrationPhase.Registered, 3, 2,
            [new WriterRootRegistration(@"T:\source", Identity, []), root]);
        var document = new SpaceRegistryDocument(Scope, 3, WriterCatalogState.NotInitialized, [], [session]);
        WriterRootRegistration read = SpaceRegistryCodec.Deserialize(SpaceRegistryCodec.Serialize(document)).WriterSessions[0].Roots[1];
        Assert.Equal(parent, read.OriginParentIdentity);
        Assert.Equal(@"T:\dest", read.OriginParentPath);
        Assert.Equal(WriterRootPurpose.LegacyBackupDestination, read.Purpose);
        Assert.Throws<ArgumentException>(() => new WriterRootRegistration(@"T:\dest", parent, ["new"],
            WriterRootPurpose.LegacyBackupDestination, Id(10)));
        Assert.Empty(document.Ownerships); // No invented legacy logical SpaceId.
    }

    private const string Scope = "S-1-5-21-1-2-3-1001";
    private static Guid Id(int value) => Guid.ParseExact(value.ToString("X32"), "N");
    private static RootIdentity Identity => new(7, "00000000000000000000000000000001");
    private static RootIdentity SecondIdentity => new(7, "00000000000000000000000000000002");
    private static SpaceRegistryDocument CompatibleTwoOwners()
    {
        var first = new SpaceRootRegistration(new SpaceId(Id(4)), @"T:\literal-space", Identity, new string('A', 64));
        var second = new SpaceRootRegistration(new SpaceId(Id(7)), @"T:\literal-second", SecondIdentity, new string('B', 64));
        return new SpaceRegistryDocument(Scope, 1, [first, second],
            [new RootClaimLeaseReference(Id(6), Id(5), first.SpaceId, first.Identity)]);
    }
    private static WriterSessionRegistration Legacy(WriterSessionState state) =>
        new(WriterSessionReference.ForLegacy(new LegacyOwnerInstanceId(Id(1)), Id(2), Id(3)), state,
            WriterRegistrationPhase.Registered, 3, 2, [new WriterRootRegistration(@"T:\literal-root", Identity, [])]);

    private sealed class NeverResolve : ISpaceRootIdentityResolver
    {
        public bool Called { get; private set; }
        public IRootIdentityHandle Resolve(string path)
        {
            Called = true;
            throw new InvalidOperationException("pure.must_not_resolve");
        }
    }
}
