using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Spaces;

/// <summary>Only literal IDs, copied CLR collections and pure decisions. No discovery I/O.</summary>
public sealed class LegacyWriterAdmissionPolicyTests
{
    [Fact]
    public void Legacy_owner_has_no_managed_id_and_epoch_lease_and_kind_are_distinct()
    {
        WriterSessionReference legacy = Legacy();
        WriterSessionReference managed = Managed();
        Assert.Equal(WriterOwnerKind.Legacy, legacy.Kind);
        Assert.Null(legacy.ManagedSpaceId);
        Assert.NotNull(legacy.LegacyOwnerInstanceId);
        Assert.Equal(WriterOwnerKind.Managed, managed.Kind);
        Assert.Null(managed.LegacyOwnerInstanceId);
        Assert.NotEqual(legacy, managed);
        Assert.NotEqual(legacy, Legacy(epoch: 11));
        Assert.NotEqual(legacy, Legacy(lease: 21));
        Assert.Throws<ArgumentException>(() => new LegacyOwnerInstanceId(Guid.Empty));
        Assert.Throws<ArgumentException>(() => WriterSessionReference.ForLegacy(default, Id(10), Id(20)));
        Assert.Throws<ArgumentException>(() => WriterSessionReference.ForLegacy(new(Id(1)), Guid.Empty, Id(20)));
        Assert.Throws<ArgumentException>(() => WriterSessionReference.ForManaged(default, Id(10), Id(20)));
    }

    [Fact]
    public void Healthy_control_with_explicit_not_initialized_catalog_allows_only_legacy_preflight()
    {
        WriterAdmissionSnapshot snapshot = Snapshot(catalog: WriterCatalogState.NotInitialized);
        Assert.Equal(WriterAdmissionDecision.AllowedByPureModel, Evaluate(Request(Legacy(), [Root(1)]), snapshot));
        Assert.Equal(WriterAdmissionDecision.CatalogNotInitialized,
            Evaluate(Request(Managed(), [Root(1)], WriterAdmissionPurpose.CreateManaged), snapshot));
        Assert.Equal(1, SpaceDescriptorContract.SchemaVersion);
        Assert.Equal(1, SpaceDescriptorContract.WriterProtocolVersion);
        Assert.Equal(2, WriterAdmissionProtocol.Version);
    }

    [Theory]
    [InlineData(WriterControlState.Unknown)]
    [InlineData(WriterControlState.Missing)]
    [InlineData(WriterControlState.Corrupt)]
    [InlineData(WriterControlState.Unsupported)]
    public void Missing_or_unknown_control_is_not_an_empty_healthy_catalog(WriterControlState state)
    {
        Assert.Equal(WriterAdmissionDecision.ControlUnavailable,
            Evaluate(Request(Legacy(), [Root(1)]), Snapshot(control: state)));
    }

    [Fact]
    public void Unknown_catalog_or_unsupported_protocol_or_old_generation_does_not_grant()
    {
        WriterAdmissionRequest request = Request(Legacy(), [Root(1)]);
        Assert.Equal(WriterAdmissionDecision.CatalogUnavailable, Evaluate(request, Snapshot(catalog: WriterCatalogState.Unknown)));
        Assert.Equal(WriterAdmissionDecision.UnsupportedProtocol, Evaluate(request, Snapshot(version: 1)));
        Assert.Equal(WriterAdmissionDecision.StaleGeneration, Evaluate(request, Snapshot(generation: 8)));
        Assert.Equal(WriterAdmissionDecision.SnapshotInconsistent,
            Evaluate(request, Snapshot(owners: [Owner(1, Root(2))], catalog: WriterCatalogState.NotInitialized)));
    }

    [Fact]
    public void Truly_disjoint_legacy_sessions_can_coexist_without_global_single_instance_rule()
    {
        WriterSessionFootprint first = Session(Legacy(), [Root(1)]);
        WriterAdmissionSnapshot snapshot = Snapshot([first]);
        Assert.Equal(WriterAdmissionDecision.AllowedByPureModel,
            Evaluate(Request(Legacy(owner: 2, lease: 22), [Root(2)]), snapshot));
    }

    [Fact]
    public void Later_explicit_catalog_initialization_does_not_hide_an_earlier_legacy_footprint()
    {
        WriterSessionFootprint earlierLegacy = Session(Legacy(), [Root(1)]);
        WriterAdmissionSnapshot controlOnly = Snapshot([earlierLegacy], catalog: WriterCatalogState.NotInitialized);
        Assert.Equal(WriterAdmissionDecision.AllowedByPureModel,
            Evaluate(Request(earlierLegacy.Reference, [Root(1)], WriterAdmissionPurpose.ReenterSession, revision: 1), controlOnly));
        // Runtime publication/registration is NOT implemented by these snapshots.
        WriterAdmissionSnapshot initialized = Snapshot(controlOnly.Sessions, catalog: WriterCatalogState.Initialized);
        Assert.Equal(WriterAdmissionDecision.WriteRootConflict,
            Evaluate(Request(Managed(), [Root(1)], WriterAdmissionPurpose.CreateManaged), initialized));
        Assert.Equal(WriterAdmissionDecision.AllowedByPureModel,
            Evaluate(Request(Managed(), [Root(2)], WriterAdmissionPurpose.CreateManaged), initialized));
    }

    [Theory]
    [InlineData("same")]
    [InlineData("alias")]
    [InlineData("parent")]
    [InlineData("child")]
    public void Independent_legacy_writers_cannot_overlap_any_writable_root(string relationship)
    {
        WriterRootReservation reserved = relationship == "parent" ? Root(2, 1, 99) : Root(1);
        WriterRootReservation requested = relationship switch
        {
            "alias" => WriterRootReservation.Existing(new RootIdentitySnapshot(Physical(1).Identity,
                @"T:\literal-alias", [Physical(99).Identity], true)),
            "child" => Root(2, 1, 99),
            _ => Root(1)
        };
        Assert.Equal(WriterAdmissionDecision.WriteRootConflict,
            Evaluate(Request(Legacy(2, lease: 22), [requested]), Snapshot([Session(Legacy(), [reserved])])));
    }

    [Fact]
    public void Every_data_database_and_media_root_in_union_is_checked()
    {
        WriterSessionFootprint first = Session(Legacy(), [Root(1), Root(2), Root(3)]);
        Assert.Equal(WriterAdmissionDecision.WriteRootConflict,
            Evaluate(Request(Legacy(2, lease: 22), [Root(4), Root(3)]), Snapshot([first])));
    }

    [Fact]
    public void Exact_active_session_can_reenter_with_nested_roots_but_not_shrink_old_snapshot_union()
    {
        WriterSessionFootprint first = Session(Legacy(), [Root(1)]);
        WriterSessionFootprint extended = first.WithAdditionalUsedRoots([Root(2), Root(3, 1, 99)]);
        Assert.Equal(2, extended.Revision);
        Assert.Single(first.UsedRootUnion);
        Assert.Collection(extended.UsedRootUnion,
            root => Assert.Equal(Physical(1).Identity, root.Anchor.Identity),
            root => Assert.Equal(Physical(2).Identity, root.Anchor.Identity),
            root => Assert.Equal(Physical(3).Identity, root.Anchor.Identity));
        Assert.Equal(WriterAdmissionDecision.AllowedByPureModel,
            Evaluate(Request(first.Reference, extended.UsedRootUnion.ToArray(),
                WriterAdmissionPurpose.ReenterSession, revision: first.Revision), Snapshot([first])));
        Assert.Equal(WriterAdmissionDecision.UsedRootUnionWouldShrink,
            Evaluate(Request(first.Reference, [Root(2)], WriterAdmissionPurpose.ReenterSession,
                revision: first.Revision), Snapshot([first])));
    }

    [Fact]
    public void A_to_B_then_C_preserves_all_used_roots_even_when_a_save_fails_elsewhere()
    {
        WriterSessionFootprint a = Session(Legacy(), [Root(1)]);
        WriterSessionFootprint ab = a.WithAdditionalUsedRoots([Root(2)]);
        WriterSessionFootprint abc = ab.WithAdditionalUsedRoots([Root(3)]);
        foreach (int root in new[] { 1, 2, 3 })
            Assert.Equal(WriterAdmissionDecision.WriteRootConflict,
                Evaluate(Request(Legacy(2, lease: 22), [Root(root)]), Snapshot([abc])));
        Assert.Equal(3, abc.Revision);
        Assert.Equal(1, a.Revision);
    }

    [Fact]
    public void Cross_epoch_or_lease_is_not_same_session_reentry_even_for_disjoint_paths()
    {
        WriterAdmissionSnapshot snapshot = Snapshot([Session(Legacy(), [Root(1)])]);
        Assert.Equal(WriterAdmissionDecision.SessionIdentityConflict,
            Evaluate(Request(Legacy(epoch: 11), [Root(2)]), snapshot));
        Assert.Equal(WriterAdmissionDecision.SessionIdentityConflict,
            Evaluate(Request(Legacy(lease: 21), [Root(2)]), snapshot));
        Assert.Equal(WriterAdmissionDecision.StaleRevision,
            Evaluate(Request(Legacy(), [Root(1)], revision: 0), snapshot));
        Assert.Equal(WriterAdmissionDecision.StaleRevision,
            Evaluate(Request(Legacy(), [Root(1)], WriterAdmissionPurpose.ReenterSession, revision: 1), Snapshot()));
    }

    [Theory]
    [InlineData(WriterSessionState.Closing, WriterLeaseObservation.HeldBySession, WriterAdmissionDecision.SessionNotActive)]
    [InlineData(WriterSessionState.CrashedUnconfirmed, WriterLeaseObservation.HeldBySession, WriterAdmissionDecision.QuiescenceUnconfirmed)]
    [InlineData(WriterSessionState.Active, WriterLeaseObservation.ParentLeaseAvailable, WriterAdmissionDecision.QuiescenceUnconfirmed)]
    public void Closing_or_uncertain_session_cannot_reenter_or_extend(WriterSessionState state,
        WriterLeaseObservation observation, WriterAdmissionDecision expected)
    {
        WriterSessionFootprint session = Session(Legacy(), [Root(1)], state, observation);
        Assert.Equal(expected, Evaluate(Request(session.Reference, [Root(1)],
            WriterAdmissionPurpose.ReenterSession, revision: 1), Snapshot([session])));
        Assert.Throws<InvalidOperationException>(() => session.WithAdditionalUsedRoots([Root(2)]));
    }

    [Theory]
    [InlineData(WriterSessionState.CrashedUnconfirmed, WriterLeaseObservation.HeldBySession)]
    [InlineData(WriterSessionState.Active, WriterLeaseObservation.ParentLeaseAvailable)]
    public void Free_parent_lease_or_crash_does_not_remove_legacy_reservation(
        WriterSessionState state, WriterLeaseObservation observation)
    {
        WriterSessionFootprint session = Session(Legacy(), [Root(1)], state, observation);
        WriterAdmissionSnapshot snapshot = Snapshot([session]);
        Assert.Equal(WriterAdmissionDecision.QuiescenceUnconfirmed,
            Evaluate(Request(Legacy(2, lease: 22), [Root(1)]), snapshot));
        Assert.Equal(WriterAdmissionDecision.QuiescenceUnconfirmed,
            Evaluate(Request(Managed(), [Root(1)], WriterAdmissionPurpose.CreateManaged), snapshot));
        Assert.Same(session, Assert.Single(snapshot.Sessions));
        Assert.Equal(WriterAdmissionDecision.AllowedByPureModel,
            Evaluate(Request(Legacy(2, lease: 22), [Root(2)]), snapshot));
    }

    [Theory]
    [InlineData(WriterSessionState.CrashedUnconfirmed, WriterLeaseObservation.HeldBySession)]
    [InlineData(WriterSessionState.Active, WriterLeaseObservation.ParentLeaseAvailable)]
    public void Managed_orphan_risk_is_not_treated_as_automatic_safe_takeover(
        WriterSessionState state, WriterLeaseObservation observation)
    {
        WriterSessionFootprint session = Session(Managed(), [Root(1)], state, observation);
        WriterAdmissionSnapshot snapshot = Snapshot([session], [Owner(1, Root(1))]);
        Assert.Equal(WriterAdmissionDecision.QuiescenceUnconfirmed,
            Evaluate(Request(Managed(epoch: 11, lease: 21), [Root(1)], WriterAdmissionPurpose.OpenManaged), snapshot));
        Assert.Equal(WriterAdmissionDecision.QuiescenceUnconfirmed,
            Evaluate(Request(session.Reference, [Root(1)], WriterAdmissionPurpose.ReenterSession, revision: 1), snapshot));
        Assert.Single(snapshot.ManagedOwnerships);
        Assert.Single(snapshot.Sessions);
    }

    [Fact]
    public void Inactive_managed_ownership_still_excludes_legacy_and_other_space_and_rejects_clone()
    {
        WriterAdmissionSnapshot snapshot = Snapshot(owners: [Owner(1, Root(1))]);
        Assert.Equal(WriterAdmissionDecision.PersistentOwnershipConflict, Evaluate(Request(Legacy(), [Root(1)]), snapshot));
        Assert.Equal(WriterAdmissionDecision.PersistentOwnershipConflict,
            Evaluate(Request(Managed(space: 2), [Root(1)], WriterAdmissionPurpose.CreateManaged), snapshot));
        Assert.Equal(WriterAdmissionDecision.SameIdClone,
            Evaluate(Request(Managed(), [Root(2)], WriterAdmissionPurpose.OpenManaged), snapshot));
        Assert.Equal(WriterAdmissionDecision.AllowedByPureModel,
            Evaluate(Request(Managed(), [Root(1)], WriterAdmissionPurpose.OpenManaged), snapshot));
        Assert.Equal(WriterAdmissionDecision.ManagedOwnershipAlreadyExists,
            Evaluate(Request(Managed(), [Root(1)], WriterAdmissionPurpose.CreateManaged), snapshot));
    }

    [Fact]
    public void New_managed_root_checks_legacy_union_and_external_write_roots()
    {
        WriterAdmissionSnapshot snapshot = Snapshot([Session(Legacy(), [Root(1)])]);
        Assert.Equal(WriterAdmissionDecision.WriteRootConflict,
            Evaluate(Request(Managed(), [Root(1)], WriterAdmissionPurpose.CreateManaged), snapshot));
        Assert.Equal(WriterAdmissionDecision.AllowedByPureModel,
            Evaluate(Request(Managed(), [Root(2)], WriterAdmissionPurpose.CreateManaged), snapshot));
        Assert.Equal(WriterAdmissionDecision.ExternalManagedWriteRootUnsupported,
            Evaluate(Request(Managed(), [Root(2), Root(3)], WriterAdmissionPurpose.CreateManaged), snapshot));
        Assert.Equal(WriterAdmissionDecision.ManagedOwnershipMissing,
            Evaluate(Request(Managed(), [Root(2)], WriterAdmissionPurpose.OpenManaged), snapshot));
    }

    [Fact]
    public void Existing_managed_writer_needs_exact_private_session_reentry_not_new_acquire()
    {
        WriterSessionFootprint session = Session(Managed(), [Root(1)]);
        WriterAdmissionSnapshot snapshot = Snapshot([session], [Owner(1, Root(1))]);
        Assert.Equal(WriterAdmissionDecision.InvalidRequest,
            Evaluate(Request(session.Reference, [Root(1)], WriterAdmissionPurpose.OpenManaged, revision: 1), snapshot));
        Assert.Equal(WriterAdmissionDecision.AllowedByPureModel,
            Evaluate(Request(session.Reference, [Root(1)], WriterAdmissionPurpose.ReenterSession, revision: 1), snapshot));
        Assert.Equal(WriterAdmissionDecision.SessionIdentityConflict,
            Evaluate(Request(Managed(epoch: 11, lease: 21), [Root(1)], WriterAdmissionPurpose.OpenManaged), snapshot));
    }

    [Fact]
    public void Prospective_roots_use_anchor_identity_and_component_boundaries_instead_of_path_hash_or_prefix()
    {
        WriterRootReservation a = Future(Physical(1), "new");
        WriterRootReservation alias = Future(new RootIdentitySnapshot(Physical(1).Identity,
            @"T:\alias", [Physical(99).Identity], true), "NEW");
        Assert.Equal(WriterRootRelation.Same, a.RelateTo(alias));
        Assert.Equal(WriterRootRelation.Disjoint, a.RelateTo(Future(Physical(1), "newer")));
        Assert.Equal(WriterRootRelation.Contains, a.RelateTo(Future(Physical(1), "new", "child")));
        Assert.Equal(WriterRootRelation.ContainedBy, a.RelateTo(Root(1)));
        Assert.Equal(WriterRootReservationKind.ProspectiveDirectory, a.Kind);
        Assert.Equal(Physical(1).Identity, a.Anchor.Identity); // Ancestor ID, NOT a target ID.
        Assert.Equal("new", Assert.Single(a.UnresolvedComponents));
        Assert.Equal(WriterAdmissionDecision.WriteRootConflict,
            Evaluate(Request(Legacy(2, lease: 22), [alias]), Snapshot([Session(Legacy(), [a])])));
        Assert.Equal(WriterAdmissionDecision.AllowedByPureModel,
            Evaluate(Request(Legacy(2, lease: 22), [Future(Physical(1), "newer")]), Snapshot([Session(Legacy(), [a])])));
    }

    [Fact]
    public void Existing_descendant_cannot_be_guessed_into_or_out_of_an_unresolved_branch()
    {
        WriterRootReservation future = Future(Physical(1), "new");
        WriterRootReservation descendant = Root(2, 1, 99);
        Assert.Equal(WriterRootRelation.Unknown, future.RelateTo(descendant));
        Assert.Equal(WriterRootRelation.Unknown, descendant.RelateTo(future));
        Assert.Equal(WriterAdmissionDecision.UnknownRootRelationship,
            Evaluate(Request(Legacy(2, lease: 22), [future]), Snapshot([Session(Legacy(), [descendant])])));
        Assert.Equal(WriterRootRelation.Unknown, Root(1, 2, 99).RelateTo(Root(2, 1, 99)));
    }

    [Fact]
    public void File_id_is_scoped_to_volume_and_prospective_components_are_not_a_created_target()
    {
        var otherVolume = WriterRootReservation.Existing(new RootIdentitySnapshot(
            new RootIdentity(8, Physical(1).Identity.FileId), @"U:\literal-model\1",
            [new RootIdentity(8, Physical(99).Identity.FileId)], true));
        Assert.Equal(WriterRootRelation.Disjoint, Root(1).RelateTo(otherVolume));
        WriterRootReservation prospective = Future(Physical(1), "new", "leaf");
        Assert.Equal(WriterAdmissionDecision.AllowedByPureModel,
            Evaluate(Request(Managed(), [prospective], WriterAdmissionPurpose.CreateManaged), Snapshot()));
        Assert.Equal(WriterRootReservationKind.ProspectiveDirectory, prospective.Kind);
        Assert.Equal(Physical(1).Identity, prospective.Anchor.Identity);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a:stream")]
    [InlineData("a.")]
    [InlineData("a ")]
    [InlineData("CON.txt")]
    [InlineData("LPT1")]
    [InlineData("a*")]
    public void Unsafe_or_alias_ambiguous_prospective_component_is_rejected(string component)
    {
        Assert.Throws<ArgumentException>(() => Future(Physical(1), component));
    }

    [Fact]
    public void Legal_utf16_and_tilde_are_representable_but_future_short_aliases_are_not_guessed()
    {
        WriterRootReservation unicode = Future(Physical(1), "资料\U0001F600~new");
        Assert.Equal("资料\U0001F600~new", Assert.Single(unicode.UnresolvedComponents));
        Assert.Equal(WriterRootRelation.Unknown, unicode.RelateTo(Future(Physical(1), "different")));
        Assert.Throws<ArgumentException>(() => Future(Physical(1), new string('\uD800', 1)));
        Assert.Throws<ArgumentException>(() => Future(Physical(1), new string('\uDC00', 1)));
    }

    [Fact]
    public void Fresh_first_missing_observation_can_separate_existing_sibling_branches_without_a_target_identity()
    {
        WriterRootReservation unknown = Future(Physical(1), "new");
        WriterRootReservation observed = WriterRootReservation.Prospective(Physical(1), ["new"], firstMissingComponentVerified: true);
        Assert.Equal(WriterRootRelation.Unknown, unknown.RelateTo(Root(2, 1, 99)));
        Assert.Equal(WriterRootRelation.Disjoint, observed.RelateTo(Root(2, 1, 99)));
        Assert.Equal(WriterRootRelation.ContainedBy, observed.RelateTo(Root(1)));
        Assert.Equal(WriterRootReservationKind.ProspectiveDirectory, observed.Kind);
        Assert.Equal(Physical(1).Identity, observed.Anchor.Identity);
    }

    [Fact]
    public void Durable_creating_without_ownership_reserves_roots_but_ordinary_reentry_cannot_promote_it()
    {
        WriterRootReservation future = WriterRootReservation.Prospective(Physical(1), ["new"], firstMissingComponentVerified: true);
        var creating = new WriterSessionFootprint(Managed(), WriterSessionState.Active,
            WriterLeaseObservation.HeldBySession, 1, [future], WriterSessionPhase.Creating);
        WriterAdmissionSnapshot snapshot = Snapshot([creating]);
        Assert.Equal(WriterAdmissionDecision.SessionNotActive, Evaluate(Request(creating.Reference,
            [future], WriterAdmissionPurpose.ReenterSession, revision: 1), snapshot));
        Assert.Equal(WriterAdmissionDecision.WriteRootConflict, Evaluate(Request(Legacy(), [Root(1)]), snapshot));
        Assert.Equal(WriterAdmissionDecision.AllowedByPureModel,
            Evaluate(Request(Legacy(), [Root(2, 1, 99)]), snapshot));
        Assert.Throws<InvalidOperationException>(() => creating.WithAdditionalUsedRoots([Root(2)]));
        Assert.Empty(snapshot.ManagedOwnerships);
    }

    [Fact]
    public void Managed_sibling_requires_scoped_operation_purpose_and_cannot_bypass_another_space_owner()
    {
        WriterSessionReference owner = Managed();
        WriterAdmissionSnapshot snapshot = Snapshot([Session(owner, [Root(1)])], [Owner(1, Root(1))]);
        Assert.Equal(WriterAdmissionDecision.ExternalManagedWriteRootUnsupported,
            Evaluate(Request(owner, [Root(1), Root(2)], WriterAdmissionPurpose.ReenterSession, revision: 1), snapshot));
        WriterRootReservation staged = Root(2).WithOperationPurpose(WriterRootPurpose.ManagedRestoreStaging, Id(200));
        Assert.Equal(WriterAdmissionDecision.AllowedByPureModel,
            Evaluate(Request(owner, [Root(1), staged], WriterAdmissionPurpose.ReenterSession, revision: 1), snapshot));
        Assert.Equal(WriterAdmissionDecision.InvalidRequest,
            Evaluate(Request(owner, [Root(1), staged], WriterAdmissionPurpose.OpenManaged), snapshot));
        WriterAdmissionSnapshot otherOwner = Snapshot([Session(owner, [Root(1)])], [Owner(1, Root(1)), Owner(2, Root(2))]);
        Assert.Equal(WriterAdmissionDecision.PersistentOwnershipConflict,
            Evaluate(Request(owner, [Root(1), staged], WriterAdmissionPurpose.ReenterSession, revision: 1), otherOwner));
        // Only a pure necessary condition; no owned root or private use is minted.
    }

    [Fact]
    public void Released_operation_root_stays_in_union_and_its_purpose_nonce_cannot_be_changed()
    {
        WriterSessionReference owner = Managed();
        WriterRootReservation work = Root(2).WithOperationPurpose(WriterRootPurpose.ManagedRestoreStaging, Id(200));
        WriterAdmissionSnapshot snapshot = Snapshot([Session(owner, [Root(1), work])], [Owner(1, Root(1))]);
        Assert.Equal(WriterAdmissionDecision.UsedRootUnionWouldShrink,
            Evaluate(Request(owner, [Root(1)], WriterAdmissionPurpose.ReenterSession, revision: 1), snapshot));
        WriterRootReservation otherNonce = Root(2).WithOperationPurpose(WriterRootPurpose.ManagedRestoreStaging, Id(201));
        Assert.Equal(WriterAdmissionDecision.UsedRootUnionWouldShrink,
            Evaluate(Request(owner, [Root(1), otherNonce], WriterAdmissionPurpose.ReenterSession, revision: 1), snapshot));
        Assert.Equal(WriterAdmissionDecision.AllowedByPureModel,
            Evaluate(Request(owner, [Root(1), work], WriterAdmissionPurpose.ReenterSession, revision: 1), snapshot));
    }

    [Fact]
    public void Legacy_operation_purpose_is_bound_to_legacy_kind_and_cannot_be_used_as_a_managed_role()
    {
        WriterSessionReference legacy = Legacy();
        WriterRootReservation staged = Root(2).WithOperationPurpose(WriterRootPurpose.LegacyRestoreStaging, Id(300));
        WriterAdmissionSnapshot before = Snapshot([Session(legacy, [Root(1)])]);
        Assert.Equal(WriterAdmissionDecision.AllowedByPureModel,
            Evaluate(Request(legacy, [Root(1), staged], WriterAdmissionPurpose.ReenterSession, revision: 1), before));
        WriterRootReservation managedTag = Root(2).WithOperationPurpose(WriterRootPurpose.ManagedRestoreStaging, Id(300));
        Assert.Equal(WriterAdmissionDecision.InvalidRequest,
            Evaluate(Request(legacy, [Root(1), managedTag], WriterAdmissionPurpose.ReenterSession, revision: 1), before));
        WriterAdmissionSnapshot registered = Snapshot([Session(legacy, [Root(1), staged])]);
        Assert.Equal(WriterAdmissionDecision.UsedRootUnionWouldShrink,
            Evaluate(Request(legacy, [Root(1)], WriterAdmissionPurpose.ReenterSession, revision: 1), registered));
        Assert.Null(legacy.ManagedSpaceId);
    }

    [Fact]
    public void Unverified_identity_or_unknown_session_observation_never_grants()
    {
        var unverified = WriterRootReservation.Existing(new RootIdentitySnapshot(Physical(1).Identity,
            @"T:\unverified", [], false));
        Assert.Equal(WriterAdmissionDecision.UnknownPhysicalIdentity, Evaluate(Request(Legacy(), [unverified]), Snapshot()));
        Assert.Equal(WriterAdmissionDecision.UnknownPhysicalIdentity,
            Evaluate(Request(Legacy(), [Root(2)]), Snapshot([Session(Legacy(2, lease: 22), [unverified])])));
        Assert.Equal(WriterAdmissionDecision.SnapshotInconsistent,
            Evaluate(Request(Legacy(), [Root(2)]), Snapshot([Session(Legacy(2, lease: 22), [Root(1)],
                observation: WriterLeaseObservation.Unknown)])));
    }

    [Fact]
    public void Kind_mismatch_duplicate_lease_and_inconsistent_preexisting_overlap_are_rejected()
    {
        Assert.Equal(WriterAdmissionDecision.InvalidRequest,
            Evaluate(Request(Legacy(), [Root(1)], WriterAdmissionPurpose.OpenManaged), Snapshot()));
        Assert.Equal(WriterAdmissionDecision.SnapshotInconsistent,
            Evaluate(Request(Legacy(3, lease: 23), [Root(3)]), Snapshot(
                [Session(Legacy(), [Root(1)]), Session(Legacy(2), [Root(2)])])));
        Assert.Equal(WriterAdmissionDecision.SnapshotInconsistent,
            Evaluate(Request(Legacy(3, lease: 23), [Root(3)]), Snapshot(
                [Session(Legacy(), [Root(1)]), Session(Legacy(2, lease: 22), [Root(1)])])));
        Assert.Equal(WriterAdmissionDecision.SessionIdentityConflict,
            Evaluate(Request(Managed(lease: 20), [Root(2)], WriterAdmissionPurpose.CreateManaged),
                Snapshot([Session(Legacy(), [Root(1)])])));
    }

    [Fact]
    public void Inputs_are_copied_and_ordinal_case_fold_does_not_manufacture_physical_identity()
    {
        string[] components = ["new"];
        WriterRootReservation future = WriterRootReservation.Prospective(Physical(1), components);
        components[0] = "changed";
        WriterRootReservation[] roots = [future];
        WriterSessionFootprint session = Session(Legacy(), roots);
        WriterAdmissionRequest request = Request(Legacy(), roots);
        WriterSessionFootprint[] sessions = [session];
        WriterAdmissionSnapshot snapshot = Snapshot(sessions);
        roots[0] = Root(2);
        sessions[0] = Session(Legacy(2, lease: 22), [Root(2)]);
        Assert.Same(session, Assert.Single(snapshot.Sessions));
        Assert.Equal("new", Assert.Single(Assert.Single(session.UsedRootUnion).UnresolvedComponents));
        Assert.Same(future, Assert.Single(request.UsedRootUnion));
        var differentIdentityAtSamePath = WriterRootReservation.Existing(new RootIdentitySnapshot(Physical(2).Identity,
            Physical(1).CanonicalPath, [Physical(99).Identity], true));
        Assert.Equal(WriterRootRelation.Unknown, Root(1).RelateTo(differentIdentityAtSamePath));
    }

    [Fact]
    public void Explicit_precancellation_is_preserved_without_io_or_snapshot_mutation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        WriterAdmissionSnapshot snapshot = Snapshot();
        Assert.Throws<OperationCanceledException>(() => WriterAdmissionPolicy.Evaluate(
            Request(Legacy(), [Root(1)]), snapshot, cancellation.Token));
        Assert.Empty(snapshot.Sessions);
    }

    [Fact]
    public void Retired_roots_are_not_second_owners_and_block_overlapping_writers()
    {
        WriterRootReservation retired = Root(8);
        WriterAdmissionSnapshot snapshot = Snapshot(
            protectedRoots: [retired]);

        Assert.Equal(
            WriterAdmissionDecision.AllowedByPureModel,
            Evaluate(Request(Legacy(), [Root(1)]), snapshot));
        Assert.Equal(
            WriterAdmissionDecision.WriteRootConflict,
            Evaluate(Request(Legacy(), [retired]), snapshot));
        Assert.Equal(
            WriterAdmissionDecision.WriteRootConflict,
            Evaluate(
                Request(
                    Legacy(),
                    [WriterRootReservation.Existing(
                        new RootIdentitySnapshot(
                            Physical(80).Identity,
                            @"T:\literal-model\8\nested",
                            [Physical(8).Identity, Physical(99).Identity],
                            ancestryVerified: true))]),
                snapshot));
    }

    [Fact]
    public void Protected_root_identity_must_be_freshly_verified()
    {
        WriterRootReservation unverified = WriterRootReservation.Existing(
            new RootIdentitySnapshot(
                Physical(8).Identity,
                @"T:\literal-model\8",
                Physical(8).AncestorIdentities,
                ancestryVerified: false));

        Assert.Equal(
            WriterAdmissionDecision.UnknownPhysicalIdentity,
            Evaluate(
                Request(Legacy(), [Root(1)]),
                Snapshot(protectedRoots: [unverified])));
    }

    private static Guid Id(int value) => Guid.ParseExact(value.ToString("X32"), "N");
    private static SpaceId Space(int value) => new(Id(value));
    private static WriterSessionReference Legacy(int owner = 1, int epoch = 10, int lease = 20) =>
        WriterSessionReference.ForLegacy(new(Id(owner)), Id(epoch), Id(lease));
    private static WriterSessionReference Managed(int space = 1, int epoch = 30, int lease = 40) =>
        WriterSessionReference.ForManaged(Space(space), Id(epoch), Id(lease));
    private static RootIdentitySnapshot Physical(int value, params int[] ancestors) =>
        new(new RootIdentity(7, value.ToString("X32")), @"T:\literal-model\" + value,
            (ancestors.Length == 0 && value != 99 ? new[] { 99 } : ancestors)
                .Select(id => new RootIdentity(7, id.ToString("X32"))), true);
    private static WriterRootReservation Root(int value, params int[] ancestors) =>
        WriterRootReservation.Existing(Physical(value, ancestors));
    private static WriterRootReservation Future(RootIdentitySnapshot anchor, params string[] components) =>
        WriterRootReservation.Prospective(anchor, components);
    private static SpaceRootOwnership Owner(int id, WriterRootReservation root) =>
        new(Space(id), root.Anchor, new string('A', 64));
    private static WriterSessionFootprint Session(WriterSessionReference reference, WriterRootReservation[] roots,
        WriterSessionState state = WriterSessionState.Active,
        WriterLeaseObservation observation = WriterLeaseObservation.HeldBySession) =>
        new(reference, state, observation, 1, roots);
    private static WriterAdmissionRequest Request(WriterSessionReference reference, WriterRootReservation[] roots,
        WriterAdmissionPurpose purpose = WriterAdmissionPurpose.LegacyWrite, long revision = 0, long generation = 7) =>
        new(reference, purpose, generation, revision, roots);
    private static WriterAdmissionSnapshot Snapshot(IEnumerable<WriterSessionFootprint>? sessions = null,
        IEnumerable<SpaceRootOwnership>? owners = null, WriterCatalogState catalog = WriterCatalogState.Initialized,
        WriterControlState control = WriterControlState.Healthy, int version = 2, long generation = 7,
        IEnumerable<WriterRootReservation>? protectedRoots = null) =>
        new(control, catalog, version, generation, owners ?? [], sessions ?? [], protectedRoots);
    private static WriterAdmissionDecision Evaluate(WriterAdmissionRequest request, WriterAdmissionSnapshot snapshot) =>
        WriterAdmissionPolicy.Evaluate(request, snapshot, TestContext.Current.CancellationToken);
}
