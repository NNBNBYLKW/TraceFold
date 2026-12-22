using System.Text;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Spaces;

/// <summary>Literal metadata/header checks only. No test or discovery code opens a lease or namespace.</summary>
public sealed class RelocationRecoveryLeaseSelectionTests
{
    private const string Hash = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static Guid Id(int value) => Guid.Parse($"00000000-0000-0000-0000-{value:000000000000}");

    [Fact]
    public void Exact_registered_closed_host_selection_returns_metadata_without_minting_a_use()
    {
        ManagedRelocationJournal journal = Journal();
        var document = Envelope(journal);
        Assert.Same(journal, SpaceRegistryFile.RequireRecoverySelection(document, journal.NamespaceIdentity,
            Hash, Selector()));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Changed_epoch_or_raw_registry_cannot_select_the_old_checkpoint(bool epochChanged, bool hashChanged)
    {
        ManagedRelocationJournal journal = Journal();
        var selector = new ManagedSpaceRecoverySelector(Id(1), epochChanged ? Id(9) : Id(2), hashChanged ? new string('B', 64) : Hash);
        var error = Assert.Throws<ManagedSpaceRelocationRecoveryException>(() =>
            SpaceRegistryFile.RequireRecoverySelection(Envelope(journal), journal.NamespaceIdentity, Hash, selector));
        Assert.Equal(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, error.Code);
        Assert.Null(error.Facts);
    }

    [Fact]
    public void Namespace_physical_identity_mismatch_is_not_a_path_alias_or_stale_grant()
    {
        ManagedRelocationJournal journal = Journal();
        var error = Assert.Throws<ManagedSpaceRelocationRecoveryException>(() =>
            SpaceRegistryFile.RequireRecoverySelection(Envelope(journal), Root(99), Hash, Selector()));
        Assert.Equal(ManagedSpaceRecoveryErrorCode.IdentityMismatch, error.Code);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void Unconfirmed_host_or_unknown_publication_blocks_even_before_lease_availability_is_considered(
        bool hostClosed, bool publicationUnknown)
    {
        ManagedRelocationJournal journal = Journal(hostClosed, publicationUnknown);
        var error = Assert.Throws<ManagedSpaceRelocationRecoveryException>(() =>
            SpaceRegistryFile.RequireRecoverySelection(Envelope(journal), journal.NamespaceIdentity, Hash, Selector()));
        Assert.Equal(ManagedSpaceRecoveryErrorCode.IoUnknown, error.Code);
    }

    [Fact]
    public void Missing_registry_projection_does_not_bootstrap_or_return_an_empty_success()
    {
        var error = Assert.Throws<ManagedSpaceRelocationRecoveryException>(() =>
            SpaceRegistryFile.RequireRecoverySelection(null, Root(1), Hash, Selector()));
        Assert.Equal(ManagedSpaceRecoveryErrorCode.NotFound, error.Code);
    }

    [Fact]
    public void Persisted_recovery_epoch_and_resource_hash_round_trip_without_becoming_a_use()
    {
        var reference = new ManagedRelocationRecoveryReference(Id(7), Id(8), Hash, new string('B', 64));
        ManagedRelocationJournal journal = Journal().WithRecovery(reference);
        byte[] bytes = SpaceRegistryV3Codec.Serialize(Envelope(journal));
        var restored = Assert.Single(SpaceRegistryV3Codec.Deserialize(bytes).Relocations);
        Assert.Equal(reference, restored.Recovery);
        Assert.Equal(bytes, SpaceRegistryV3Codec.Serialize(Envelope(restored)));
        Assert.Equal(reference, journal.WithEvidence(journal.Evidence).Recovery);
        Assert.Equal(reference, journal.AbortKnownOld().Recovery);
    }

    [Fact]
    public void Recorded_unjoined_recovery_io_blocks_reacquisition_without_inspecting_pid_or_file_age()
    {
        ManagedRelocationJournal journal = Journal().WithRecovery(
            new ManagedRelocationRecoveryReference(Id(7), Id(8), Hash, new string('B', 64), ioActive: true));
        var error = Assert.Throws<ManagedSpaceRelocationRecoveryException>(() =>
            SpaceRegistryFile.RequireRecoverySelection(Envelope(journal), journal.NamespaceIdentity, Hash, Selector()));
        Assert.Equal(ManagedSpaceRecoveryErrorCode.IoUnknown, error.Code);
        Assert.Equal("prior_io_close_unconfirmed", Assert.Single(error.Blocks).Detail);
    }

    [Fact]
    public void Releasing_the_migration_fence_requires_a_released_recovery_reference()
    {
        var reference = new ManagedRelocationRecoveryReference(Id(7), Id(8), Hash, new string('B', 64));
        ManagedRelocationJournal aborted = Journal().WithRecovery(reference).AbortKnownOld();
        Assert.Throws<ArgumentException>(() => aborted.WithFenceReleased());
        ManagedRelocationJournal released = aborted.WithRecovery(reference.WithReleased()).WithFenceReleased();
        Assert.True(released.FenceReleased);
        Assert.True(released.Recovery!.Released);
        Assert.False(released.Recovery.IoActive);
    }

    [Fact]
    public void Retained_partial_database_round_trips_only_with_its_registered_target_and_recovery_reference()
    {
        ManagedRelocationJournal original = Journal().WithRecovery(new(Id(7), Id(8), Hash, Hash));
        var target = new SpaceRootRegistration(original.Source.SpaceId,
            Path.Combine(original.TargetParentPath, "new-target"), Root(4), Hash);
        var artifact = new ManagedRelocationTargetArtifact(
            "database/.relocation-" + original.MigrationId.ToString("N") + "." + Id(7).ToString("N") + ".partial.backup", 17, Hash);
        ManagedRelocationJournal journal = original.Advance(ManagedSpaceRelocationCheckpoint.TargetCreated, target,
            new(RetainedTargetArtifacts: [artifact]));
        byte[] bytes = SpaceRegistryV3Codec.Serialize(Envelope(journal));
        ManagedRelocationJournal restored = Assert.Single(SpaceRegistryV3Codec.Deserialize(bytes).Relocations);
        Assert.Equal(artifact, Assert.Single(restored.Evidence.RetainedTargetArtifacts!));
        Assert.Equal(bytes, SpaceRegistryV3Codec.Serialize(Envelope(restored)));
        Assert.Throws<ArgumentException>(() => original.WithEvidence(new(RetainedTargetArtifacts: [artifact])));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void First_real_snapshot_migrations_bind_a_null_or_empty_evidence_set(bool empty)
    {
        IReadOnlyList<string>? before = empty ? Array.Empty<string>() : null;
        var original = new ManagedRelocationEvidence(AppliedMigrations: before);
        ManagedRelocationEvidence bound = original.BindObservedMigrations(["001_schema", "002_paths"]);
        Assert.Equal(new[] { "001_schema", "002_paths" }, bound.AppliedMigrations);
        Assert.Same(before, original.AppliedMigrations);
    }

    [Fact]
    public void Already_bound_migrations_require_the_same_exact_ordered_set()
    {
        var evidence = new ManagedRelocationEvidence(AppliedMigrations: ["001_schema", "002_paths"]);
        Assert.Equal(evidence.AppliedMigrations, evidence.BindObservedMigrations(["001_schema", "002_paths"]).AppliedMigrations);
        Assert.Throws<InvalidDataException>(() => evidence.BindObservedMigrations(["002_paths", "001_schema"]));
        Assert.Throws<InvalidDataException>(() => evidence.BindObservedMigrations(["001_schema", "003_other"]));
        Assert.Equal(new[] { "001_schema", "002_paths" }, evidence.AppliedMigrations);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("duplicate")]
    [InlineData("blank")]
    public void Missing_duplicate_or_blank_observation_is_not_a_verified_migration_set(string kind)
    {
        string[] observed = kind switch { "empty" => [], "duplicate" => ["001_schema", "001_schema"], _ => [" "] };
        var error = Assert.Throws<InvalidDataException>(() => new ManagedRelocationEvidence().BindObservedMigrations(observed));
        Assert.Equal(ManagedSpaceRecoveryErrorCode.EvidenceMismatch, error.Message);
    }

    [Theory]
    [InlineData("../foreign.db")]
    [InlineData("database/space.db")]
    [InlineData("library/.relocation-00000000000000000000000000000001.00000000000000000000000000000007.partial.backup")]
    public void Retained_partial_database_cannot_name_an_arbitrary_database_or_payload(string path)
        => Assert.Throws<ArgumentException>(() => new ManagedRelocationTargetArtifact(path, 17, Hash));

    [Fact]
    public void Recovery_header_binds_new_epoch_original_resources_and_selected_raw_hash()
    {
        ManagedRelocationJournal journal = Journal();
        byte[] first = SpaceRegistryFile.RecoveryLeaseHeader(journal, Selector(), Id(7), Id(8));
        byte[] otherEpoch = SpaceRegistryFile.RecoveryLeaseHeader(journal, Selector(), Id(9), Id(8));
        byte[] otherInput = SpaceRegistryFile.RecoveryLeaseHeader(journal,
            new ManagedSpaceRecoverySelector(Id(1), Id(2), new string('B', 64)), Id(7), Id(8));
        Assert.False(first.AsSpan().SequenceEqual(otherEpoch));
        Assert.False(first.AsSpan().SequenceEqual(otherInput));
        string header = Encoding.UTF8.GetString(first);
        Assert.StartsWith("tracefold-managed-recovery-lease:3\n", header);
        Assert.Contains(journal.SourceWriter.Reference.LeaseId.ToString("D"), header);
        Assert.Contains(journal.MaintenanceLeaseId.ToString("D"), header);
        Assert.Contains(journal.SourceLeaseSha256, header);
        Assert.EndsWith(Hash + "\n", header);
    }

    [Theory]
    [InlineData(2, 8)]
    [InlineData(7, 3)]
    [InlineData(7, 4)]
    public void Recovery_resources_cannot_reuse_the_old_epoch_or_either_old_lease(int epoch, int lease)
    {
        var error = Assert.Throws<ManagedSpaceRelocationRecoveryException>(() =>
            SpaceRegistryFile.RecoveryLeaseHeader(Journal(), Selector(), Id(epoch), Id(lease)));
        Assert.Equal(ManagedSpaceRecoveryErrorCode.InvalidSelector, error.Code);
    }

    private static ManagedSpaceRecoverySelector Selector() => new(Id(1), Id(2), Hash);
    private static RootIdentity Root(int value) => new(1, value.ToString("X32"));
    private static ManagedRelocationJournal Journal(bool hostClosed = true, bool publicationUnknown = false)
    {
        SpaceId space = SpaceId.Parse("11111111-1111-1111-1111-111111111111");
        var source = new SpaceRootRegistration(space, @"C:\owned\source", Root(2), Hash);
        var writer = new WriterSessionRegistration(WriterSessionReference.ForManaged(space, Id(5), Id(4)),
            WriterSessionState.Closing, WriterRegistrationPhase.Registered, 2, 2,
            [new WriterRootRegistration(source.CanonicalPath, source.Identity, [])]);
        return new(Id(1), Id(2), Id(3), Root(1), source, writer, Hash, Hash, @"C:\owned\target-parent",
            Root(3), ["new-target"], 4, Hash, ManagedSpaceRelocationCheckpoint.SourceDrained,
            publicationUnknown: publicationUnknown, sourceHostClosed: hostClosed);
    }
    private static SpaceRegistryV3Document Envelope(ManagedRelocationJournal journal) => new(
        new SpaceRegistryDocument("S-1-5-21-1-2-3-1001", 5, WriterCatalogState.Initialized, [journal.Source], []),
        [journal], []);
}
