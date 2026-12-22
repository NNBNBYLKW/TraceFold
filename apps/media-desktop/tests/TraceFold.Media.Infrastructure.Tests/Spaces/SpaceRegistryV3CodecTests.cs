using System.Text;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

public sealed class SpaceRegistryV3CodecTests
{
    private const string Scope = "S-1-5-21-1-2-3-1001";
    private const string Hash = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    [Fact]
    public void V2_round_trip_keeps_v2_wire_and_does_not_add_maintenance_fields()
    {
        ManagedRelocationJournal journal = Journal();
        var v2 = new SpaceRegistryDocument(Scope, 9, WriterCatalogState.Initialized, [journal.Source], [journal.SourceWriter]);
        byte[] wire = SpaceRegistryCodec.Serialize(v2);
        Assert.Equal(wire, SpaceRegistryCodec.Serialize(SpaceRegistryCodec.Deserialize(wire)));
        string json = Encoding.UTF8.GetString(wire);
        Assert.Contains("\"schemaVersion\":2", json);
        Assert.Contains("\"writerProtocolVersion\":2", json);
        Assert.DoesNotContain("managedRelocations", json);
        Assert.DoesNotContain("maintenanceLease", json);
    }

    [Fact]
    public void Explicit_v3_round_trip_preserves_header2_source_and_prospective_target_without_identity()
    {
        SpaceRegistryV3Document original = Reserved();
        byte[] bytes = SpaceRegistryV3Codec.Serialize(original);
        SpaceRegistryV3Document restored = SpaceRegistryV3Codec.Deserialize(bytes);
        Assert.Equal(bytes, SpaceRegistryV3Codec.Serialize(restored));
        ManagedRelocationJournal journal = Assert.Single(restored.Relocations);
        Assert.Equal(2, journal.SourceWriter.LeaseHeaderVersion);
        Assert.Equal(original.Relocations[0].MigrationId, journal.MigrationId);
        Assert.Equal(original.Relocations[0].SourceLeaseSha256, journal.SourceLeaseSha256);
        Assert.Null(journal.Target);
        Assert.Equal(new[] { "fresh" }, journal.TargetSuffix);
        Assert.Empty(restored.RetiredRoots);
        string json = Encoding.UTF8.GetString(bytes);
        Assert.Contains("\"schemaVersion\":3", json);
        Assert.Contains("\"purpose\":\"Relocate\"", json);
        Assert.DoesNotContain("displayName", json);
        Assert.DoesNotContain("layoutKind", json);
        Assert.DoesNotContain("\"schemaVersion\":2", json);
    }

    [Fact]
    public void Old_v2_codec_rejects_v3_and_v3_codec_does_not_upgrade_v2()
    {
        SpaceRegistryV3Document v3 = Reserved();
        byte[] v2 = SpaceRegistryCodec.Serialize(v3.Registry);
        byte[] v3Bytes = SpaceRegistryV3Codec.Serialize(v3);
        Assert.Throws<InvalidDataException>(() => SpaceRegistryCodec.Deserialize(v3Bytes));
        Assert.Throws<InvalidDataException>(() => SpaceRegistryV3Codec.Deserialize(v2));
    }

    [Theory]
    [InlineData("\"schemaVersion\":3", "\"schemaVersion\":4")]
    [InlineData("\"writerProtocolVersion\":3", "\"writerProtocolVersion\":2")]
    [InlineData("\"purpose\":\"Relocate\"", "\"purpose\":\"Backup\"")]
    [InlineData("\"checkpoint\":\"SourceReserved\"", "\"checkpoint\":\"UnknownStep\"")]
    [InlineData("\"checkpoint\":\"SourceReserved\"", "\"checkpoint\":\"0\"")]
    [InlineData("\"maintenanceLeaseHeaderVersion\":3", "\"maintenanceLeaseHeaderVersion\":2")]
    public void Unsupported_wire_versions_purposes_headers_and_checkpoint_spellings_fail_closed(string before, string after)
    {
        string wire = Encoding.UTF8.GetString(SpaceRegistryV3Codec.Serialize(Reserved()));
        Assert.Contains(before, wire);
        Assert.Throws<InvalidDataException>(() => SpaceRegistryV3Codec.Deserialize(
            Encoding.UTF8.GetBytes(wire.Replace(before, after, StringComparison.Ordinal))));
    }

    [Theory]
    [InlineData("\"generation\":10,")]
    [InlineData("\"Generation\":10,")]
    [InlineData("\"descriptor\":{},")]
    public void Duplicate_case_variant_and_shadow_descriptor_fields_are_rejected(string prefix)
    {
        string wire = Encoding.UTF8.GetString(SpaceRegistryV3Codec.Serialize(Reserved()));
        Assert.Throws<InvalidDataException>(() => SpaceRegistryV3Codec.Deserialize(Encoding.UTF8.GetBytes("{" + prefix + wire[1..])));
    }

    [Theory]
    [InlineData("ManagedRelocationSource")]
    [InlineData("ManagedRelocationTarget")]
    [InlineData("Relocate")]
    public void New_purposes_cannot_be_masqueraded_as_v2(string purpose)
    {
        ManagedRelocationJournal journal = Journal();
        byte[] bytes = SpaceRegistryCodec.Serialize(new(Scope, 9, WriterCatalogState.Initialized,
            [journal.Source], [journal.SourceWriter]));
        string wire = Encoding.UTF8.GetString(bytes).Replace("\"purpose\":\"General\"",
            "\"purpose\":\"" + purpose + "\"", StringComparison.Ordinal);
        Assert.Contains(purpose, wire);
        Assert.Throws<InvalidDataException>(() => SpaceRegistryCodec.Deserialize(Encoding.UTF8.GetBytes(wire)));
    }

    [Fact]
    public void Another_session_blocks_namespace_upgrade_even_for_a_different_space()
    {
        ManagedRelocationJournal journal = Journal();
        var other = new SpaceRootRegistration(SpaceId.Parse("22222222-2222-2222-2222-222222222222"),
            @"T:\another", new RootIdentity(1, "00000000000000000000000000000008"), Hash);
        var reference = WriterSessionReference.ForManaged(other.SpaceId,
            Guid.Parse("22222222-0000-0000-0000-000000000001"), Guid.Parse("22222222-0000-0000-0000-000000000002"));
        var writer = new WriterSessionRegistration(reference, WriterSessionState.Active, WriterRegistrationPhase.Registered,
            1, 2, [new WriterRootRegistration(other.CanonicalPath, other.Identity, [])]);
        var core = new SpaceRegistryDocument(Scope, 10, WriterCatalogState.Initialized,
            [journal.Source, other], [journal.SourceWriter, writer]);
        Assert.Throws<ArgumentException>(() => new SpaceRegistryV3Document(core, [journal], []));
    }

    [Theory]
    [InlineData("header")]
    [InlineData("phase")]
    [InlineData("path")]
    [InlineData("identity")]
    [InlineData("components")]
    [InlineData("purpose")]
    [InlineData("operation")]
    [InlineData("originPath")]
    [InlineData("originIdentity")]
    [InlineData("order")]
    public void Same_reference_and_revision_do_not_hide_a_different_source_header_phase_or_ordered_union(string difference)
    {
        ManagedRelocationJournal seed = Journal();
        WriterSessionRegistration expected = seed.SourceWriter;
        WriterSessionRegistration current;
        if (difference is "header" or "phase")
        {
            current = new(expected.Reference, expected.State,
                difference == "phase" ? WriterRegistrationPhase.Initializing : expected.Phase,
                expected.Revision, difference == "header" ? 1 : 2, expected.Roots);
        }
        else
        {
            var parent = new RootIdentity(1, "00000000000000000000000000000010");
            var first = new WriterRootRegistration(@"T:\work\first", new RootIdentity(1, "00000000000000000000000000000011"),
                [], WriterRootPurpose.ManagedTemporaryWork, Guid.Parse("33333333-0000-0000-0000-000000000001"), @"T:\work", parent);
            var second = new WriterRootRegistration(@"T:\backups\second", new RootIdentity(1, "00000000000000000000000000000012"),
                [], WriterRootPurpose.ManagedBackupDestination, Guid.Parse("33333333-0000-0000-0000-000000000002"), @"T:\backups", parent);
            expected = new(expected.Reference, expected.State, expected.Phase, expected.Revision, 2,
                [expected.Roots[0], first, second]);
            var changed = new WriterRootRegistration(difference == "path" ? @"T:\work\changed" : first.AnchorPath,
                difference == "identity" ? new RootIdentity(1, "00000000000000000000000000000013") : first.AnchorIdentity,
                difference == "components" ? new[] { "unresolved" } : [],
                difference == "purpose" ? WriterRootPurpose.ManagedLibraryIncoming : first.Purpose,
                difference == "operation" ? Guid.Parse("33333333-0000-0000-0000-000000000003") : first.OperationId,
                difference == "originPath" ? @"T:\changed-parent" : first.OriginParentPath,
                difference == "originIdentity" ? new RootIdentity(1, "00000000000000000000000000000014") : first.OriginParentIdentity);
            current = new(expected.Reference, expected.State, expected.Phase, expected.Revision, 2,
                difference == "order" ? new[] { expected.Roots[0], second, first } : [expected.Roots[0], changed, second]);
        }
        ManagedRelocationJournal journal = WithSourceWriter(seed, expected);
        var core = new SpaceRegistryDocument(Scope, 10, WriterCatalogState.Initialized, [journal.Source], [current]);
        // Show the counterexample remains a valid common v2 shape before imposing the v3 handoff invariant.
        SpaceRegistryDocument commonValidated = SpaceRegistryCodec.Deserialize(SpaceRegistryCodec.Serialize(core));
        Assert.Equal(journal.SourceWriter.Reference, Assert.Single(commonValidated.WriterSessions).Reference);
        Assert.Equal(journal.SourceWriter.Revision, Assert.Single(commonValidated.WriterSessions).Revision);
        Assert.Throws<ArgumentException>(() => new SpaceRegistryV3Document(commonValidated, [journal], []));
    }

    [Fact]
    public void Handoff_record_requires_source_business_session_to_be_removed_but_does_not_release_any_handle()
    {
        ManagedRelocationJournal journal = Journal().Advance(ManagedSpaceRelocationCheckpoint.SourceDrained);
        var stale = new SpaceRegistryDocument(Scope, 11, WriterCatalogState.Initialized, [journal.Source], [journal.SourceWriter]);
        Assert.Throws<ArgumentException>(() => new SpaceRegistryV3Document(stale, [journal], []));
        var next = new SpaceRegistryV3Document(new(Scope, 11, WriterCatalogState.Initialized, [journal.Source], []), [journal], []);
        Assert.Equal(ManagedSpaceRelocationCheckpoint.SourceDrained,
            Assert.Single(SpaceRegistryV3Codec.Deserialize(SpaceRegistryV3Codec.Serialize(next)).Relocations).Checkpoint);
        // These metadata fixtures do not instantiate a coordinator, lease stream, SID or native proof.
    }

    [Fact]
    public void Drained_checkpoint_does_not_imply_host_closed_or_allow_target_creation()
    {
        ManagedRelocationJournal drained = Journal().Advance(ManagedSpaceRelocationCheckpoint.SourceDrained);
        Assert.False(drained.SourceHostClosed);
        Assert.Throws<ArgumentException>(() => drained.Advance(ManagedSpaceRelocationCheckpoint.TargetCreated, Target(drained)));
        ManagedRelocationJournal closed = drained.WithSourceHostClosed();
        Assert.True(closed.SourceHostClosed);
        Assert.NotNull(closed.Advance(ManagedSpaceRelocationCheckpoint.TargetCreated, Target(closed)).Target);
    }

    [Fact]
    public void Aborted_old_branch_keeps_fence_until_explicit_release_and_protects_owned_target()
    {
        ManagedRelocationJournal journal = Journal().Advance(ManagedSpaceRelocationCheckpoint.SourceDrained)
            .WithSourceHostClosed();
        journal = journal.Advance(ManagedSpaceRelocationCheckpoint.TargetCreated, Target(journal)).AbortKnownOld();
        var core = new SpaceRegistryDocument(Scope, 12, WriterCatalogState.Initialized, [journal.Source], []);
        Assert.Throws<ArgumentException>(() => new SpaceRegistryV3Document(core, [journal], []));
        var fenced = new SpaceRegistryV3Document(core, [journal], [journal.Target!]);
        Assert.NotNull(fenced.ActiveRelocation);
        Assert.False(journal.FenceReleased);
        ManagedRelocationJournal released = journal.WithFenceReleased();
        var terminal = new SpaceRegistryV3Document(core, [released], [journal.Target!]);
        Assert.Null(terminal.ActiveRelocation);
        Assert.Equal(journal.Source, Assert.Single(terminal.Registry.Ownerships));
        Assert.Equal(journal.Target, Assert.Single(terminal.RetiredRoots));
    }

    [Fact]
    public void Target_identity_is_required_only_after_creation_and_cannot_clone_source_identity()
    {
        ManagedRelocationJournal drained = Journal().Advance(ManagedSpaceRelocationCheckpoint.SourceDrained).WithSourceHostClosed();
        Assert.Throws<ArgumentException>(() => drained.Advance(ManagedSpaceRelocationCheckpoint.TargetCreated));
        var clone = new SpaceRootRegistration(drained.Source.SpaceId, @"T:\destination\fresh", drained.Source.Identity, Hash);
        Assert.Throws<ArgumentException>(() => drained.Advance(ManagedSpaceRelocationCheckpoint.TargetCreated, clone));
        ManagedRelocationJournal created = drained.Advance(ManagedSpaceRelocationCheckpoint.TargetCreated, Target(drained));
        Assert.NotEqual(created.Source.Identity, created.Target!.Identity);
    }

    [Fact]
    public void Checkpoints_cannot_skip_review_or_advance_after_unknown_publication()
    {
        ManagedRelocationJournal journal = Journal();
        Assert.Throws<InvalidOperationException>(() => journal.Advance(ManagedSpaceRelocationCheckpoint.OwnershipTransferred));
        ManagedRelocationJournal unknown = Journal(publicationUnknown: true);
        ManagedRelocationJournal restored = Assert.Single(SpaceRegistryV3Codec.Deserialize(
            SpaceRegistryV3Codec.Serialize(Reserved(unknown))).Relocations);
        Assert.True(restored.PublicationUnknown);
        Assert.Throws<InvalidOperationException>(() => restored.Advance(ManagedSpaceRelocationCheckpoint.SourceDrained));
    }

    [Fact]
    public void Transfer_requires_new_unique_current_owner_and_retained_old_root_reference()
    {
        ManagedRelocationJournal journal = Journal().Advance(ManagedSpaceRelocationCheckpoint.SourceDrained).WithSourceHostClosed();
        journal = journal.Advance(ManagedSpaceRelocationCheckpoint.TargetCreated, Target(journal));
        var evidence = new ManagedRelocationEvidence(Hash, Hash, 10, Hash, 12, 14, Hash, Hash,
            ManagedRelocationJournal.SnapshotName(journal.MigrationId), ["fixture"], Hash, 10);
        journal = journal.Advance(ManagedSpaceRelocationCheckpoint.SnapshotFixed, evidence: evidence)
            .Advance(ManagedSpaceRelocationCheckpoint.TargetVerified)
            .Advance(ManagedSpaceRelocationCheckpoint.Reviewed)
            .Advance(ManagedSpaceRelocationCheckpoint.OwnershipTransferred);
        var core = new SpaceRegistryDocument(Scope, 15, WriterCatalogState.Initialized, [journal.Target!], []);
        Assert.Throws<ArgumentException>(() => new SpaceRegistryV3Document(core, [journal], []));
        var transferred = new SpaceRegistryV3Document(core, [journal], [journal.Source]);
        SpaceRegistryV3Document restored = SpaceRegistryV3Codec.Deserialize(SpaceRegistryV3Codec.Serialize(transferred));
        Assert.Equal(journal.Target, Assert.Single(restored.Registry.Ownerships));
        Assert.Equal(journal.Source, Assert.Single(restored.RetiredRoots));
        Assert.Empty(restored.Registry.WriterSessions);
    }

    [Fact]
    public void Missing_snapshot_and_review_evidence_are_rejected()
    {
        ManagedRelocationJournal journal = Journal().Advance(ManagedSpaceRelocationCheckpoint.SourceDrained).WithSourceHostClosed();
        journal = journal.Advance(ManagedSpaceRelocationCheckpoint.TargetCreated, Target(journal));
        Assert.Throws<ArgumentException>(() => journal.Advance(ManagedSpaceRelocationCheckpoint.SnapshotFixed));
        journal = journal.Advance(ManagedSpaceRelocationCheckpoint.SnapshotFixed,
            evidence: new(InventorySha256: Hash, SourceDatabaseSha256: Hash, SourceDatabaseLength: 10,
                SourceSnapshotRelativePath: ManagedRelocationJournal.SnapshotName(journal.MigrationId), SourceMainSha256: Hash, SourceMainLength: 10));
        Assert.Throws<ArgumentException>(() => journal.Advance(ManagedSpaceRelocationCheckpoint.TargetVerified));
    }

    [Fact]
    public void Empty_oversize_and_malformed_inputs_are_not_defaulted_or_repaired()
    {
        Assert.Throws<InvalidDataException>(() => SpaceRegistryV3Codec.Deserialize([]));
        Assert.Throws<InvalidDataException>(() => SpaceRegistryV3Codec.Deserialize(new byte[SpaceRegistryV3Codec.MaximumByteLength + 1]));
        Assert.Throws<InvalidDataException>(() => SpaceRegistryV3Codec.Deserialize(Encoding.UTF8.GetBytes("{}")));
    }

    private static SpaceRegistryV3Document Reserved(ManagedRelocationJournal? journal = null)
    {
        journal ??= Journal();
        return new(new(Scope, 10, WriterCatalogState.Initialized, [journal.Source], [journal.SourceWriter]), [journal], []);
    }

    private static ManagedRelocationJournal Journal(bool publicationUnknown = false)
    {
        var source = new SpaceRootRegistration(SpaceId.Parse("11111111-1111-1111-1111-111111111111"),
            @"T:\source", new RootIdentity(1, "00000000000000000000000000000001"), Hash);
        var reference = WriterSessionReference.ForManaged(source.SpaceId,
            Guid.Parse("11111111-0000-0000-0000-000000000001"), Guid.Parse("11111111-0000-0000-0000-000000000002"));
        var writer = new WriterSessionRegistration(reference, WriterSessionState.Closing,
            WriterRegistrationPhase.Registered, 4, 2, [new WriterRootRegistration(source.CanonicalPath, source.Identity, [])]);
        return new(Guid.Parse("11111111-0000-0000-0000-000000000003"),
            Guid.Parse("11111111-0000-0000-0000-000000000004"), Guid.Parse("11111111-0000-0000-0000-000000000005"),
            new RootIdentity(1, "00000000000000000000000000000002"), source, writer, Hash, Hash,
            @"T:\destination", new RootIdentity(1, "00000000000000000000000000000003"), ["fresh"], 9, Hash,
            ManagedSpaceRelocationCheckpoint.SourceReserved, publicationUnknown: publicationUnknown);
    }

    private static SpaceRootRegistration Target(ManagedRelocationJournal journal) => new(journal.Source.SpaceId,
        @"T:\destination\fresh", new RootIdentity(1, "00000000000000000000000000000004"), Hash);

    private static ManagedRelocationJournal WithSourceWriter(ManagedRelocationJournal original, WriterSessionRegistration writer)
        => new(original.MigrationId, original.MaintenanceEpoch, original.MaintenanceLeaseId, original.NamespaceIdentity,
            original.Source, writer, original.SourceLeaseSha256, original.MaintenanceLeaseSha256,
            original.TargetParentPath, original.TargetParentIdentity, original.TargetSuffix,
            original.BaseGeneration, original.BaseRegistrySha256, original.Checkpoint);
}
