using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Migration;

/// <summary>
/// Supplied fake capabilities/identities and controlled Tasks only. These
/// fixtures provide no OS proof, namespace, database, file, Host or GUI effect.
/// </summary>
public sealed class ManagedSpaceMigrationServiceTests
{
    [Fact]
    public void Constructor_does_not_read_the_host_or_begin_maintenance()
    {
        var fixture = new Fixture();
        _ = fixture.Service();
        Assert.Empty(fixture.Events);
    }

    [Fact]
    public async Task Complete_pipeline_retains_one_owner_and_closes_writers_before_review_and_activation()
    {
        var fixture = new Fixture();
        ManagedSpaceMigrationResult result = await fixture.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new[] { "factory", "preflight", "seal", "begin", "drain", "handoff", "ack", "close-source", "source-closed",
            "create-target", "retain-use", "snapshot", "db-validate", "copy", "db-rebind", "audio", "db-final",
            "release-use", "release-target", "review", "confirm", "publish", "target-writer", "activate",
            "confirm-active", "complete", "release-maint" }, fixture.Events);
        Assert.Equal(ManagedSpaceMigrationOutcome.Completed, result.Outcome);
        Assert.Equal(fixture.SourceContext.SpaceId, result.Review.SpaceId);
        Assert.Equal(fixture.Maintenance.MigrationId, result.Review.MigrationId);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.New, result.Receipt.Ownership);
        Assert.True(result.Receipt.OwnershipTransferred);
        Assert.True(result.Receipt.SourceDrained);
        Assert.True(result.Receipt.SourceLeaseReleased);
        Assert.True(result.Receipt.SourceHostClosed);
        Assert.True(result.Receipt.TargetWritersClosed);
        Assert.True(result.Receipt.TargetActivated);
        Assert.True(result.Receipt.MaintenanceReleased);
        Assert.True(result.Receipt.JournalFinalized);
        Assert.Equal(1, fixture.SourceLease.DisposeCount);
        Assert.Equal(0, fixture.TargetLease.DisposeCount);
    }

    [Fact]
    public async Task Decline_retains_old_ownership_and_never_creates_a_target_writer_or_reopens_the_old_host()
    {
        var fixture = new Fixture { Decision = ManagedSpaceMigrationDecision.Decline };
        ManagedSpaceMigrationResult result = await fixture.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceMigrationOutcome.Declined, result.Outcome);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.Old, result.Receipt.Ownership);
        Assert.False(result.Receipt.OwnershipTransferred);
        Assert.True(result.Receipt.MaintenanceReleased);
        Assert.DoesNotContain("publish", fixture.Events);
        Assert.DoesNotContain("target-writer", fixture.Events);
        Assert.DoesNotContain("activate", fixture.Events);
        Assert.True(fixture.OldHostClosed);
        Assert.Equal(1, fixture.SourceLease.DisposeCount);
    }

    [Theory]
    [InlineData(ManagedSpaceMigrationQuiescenceState.Unknown)]
    [InlineData(ManagedSpaceMigrationQuiescenceState.Blocked)]
    public async Task Unconfirmed_quiescence_does_not_handoff_close_source_or_copy(ManagedSpaceMigrationQuiescenceState state)
    {
        var fixture = new Fixture { Quiescence = state };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceMigrationErrorCode.QuiescenceUnconfirmed, failure.Code);
        Assert.Equal(ManagedSpaceMigrationPhase.DrainSource, failure.Phase);
        Assert.DoesNotContain("handoff", fixture.Events);
        Assert.DoesNotContain("close-source", fixture.Events);
        Assert.DoesNotContain("snapshot", fixture.Events);
        Assert.DoesNotContain("copy", fixture.Events);
        Assert.Equal(0, fixture.SourceLease.DisposeCount);
    }

    [Fact]
    public async Task A_confirmed_label_with_unconfirmed_preview_resources_is_not_quiet_window_evidence()
    {
        var fixture = new Fixture { UnconfirmedResources = ["thumbnail.io"] };
        Assert.Equal(ManagedSpaceMigrationErrorCode.QuiescenceUnconfirmed, (await fixture.FailsAsync(TestContext.Current.CancellationToken)).Code);
        Assert.DoesNotContain("handoff", fixture.Events);
        Assert.Equal(0, fixture.SourceLease.DisposeCount);
    }

    [Fact]
    public async Task A_drain_observation_for_another_source_epoch_cannot_handoff_this_source()
    {
        var fixture = new Fixture { WrongDrainReference = true };
        Assert.Equal(ManagedSpaceMigrationErrorCode.QuiescenceUnconfirmed, (await fixture.FailsAsync(TestContext.Current.CancellationToken)).Code);
        Assert.DoesNotContain("handoff", fixture.Events);
    }

    [Fact]
    public async Task Wrapped_primary_cancellation_keeps_the_original_typed_receipt_and_cleanup_graph()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var original = new OperationCanceledException(cancel.Token);
        var underlyingCleanup = new IOException("supplied cleanup");
        var facts = new SpacesFailureFacts(original, [underlyingCleanup], SpacesFailurePhase.OperationPromotion,
            "space.relocation.copy_failed", "space.relocation.cancelled");
        var wrapped = new SpacesFailureAggregateException(facts);
        var fixture = new Fixture { FailureAt = "copy", Failure = wrapped };

        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ManagedSpaceMigrationErrorCode.Cancelled, failure.Code);
        Assert.Same(wrapped, failure.PrimaryFailure);
        Assert.Same(facts, ((ISpacesFailureFacts)failure.PrimaryFailure).FailureFacts);
        Assert.Same(underlyingCleanup, Assert.Single(facts.CleanupFailures));
        Assert.DoesNotContain("publish", fixture.Events);
    }

    [Fact]
    public async Task A_real_primary_failure_is_not_relabelled_by_cancelled_token_or_cleanup_cancellation()
    {
        using var cancel = new CancellationTokenSource();
        var primary = new IOException("supplied primary");
        var closing = new OperationCanceledException();
        var fixture = new Fixture { FailureAt = "copy", Failure = primary, UseCloseFailure = closing };
        fixture.OnStep = step => { if (step == "copy") cancel.Cancel(); };

        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(cancel.Token);

        Assert.Equal(ManagedSpaceMigrationErrorCode.Failed, failure.Code);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Same(closing, Assert.Single(failure.CleanupFailures));
        Assert.Contains(fixture.TargetContext.DataRoot.CanonicalPath, failure.Receipt.KnownOwnedPaths);
    }

    [Theory]
    [InlineData(ManagedSpaceMaintenanceOwnership.Old)]
    [InlineData(ManagedSpaceMaintenanceOwnership.Missing)]
    [InlineData(ManagedSpaceMaintenanceOwnership.Unknown)]
    public async Task A_non_new_publication_result_never_activates_a_target_or_guesses_rollback(ManagedSpaceMaintenanceOwnership ownership)
    {
        var fixture = new Fixture { Publication = ownership };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceMigrationErrorCode.OwnershipUnconfirmed, failure.Code);
        Assert.Equal(ownership, failure.Receipt.Ownership);
        Assert.Null(failure.Receipt.OwnershipTransferred);
        Assert.DoesNotContain("target-writer", fixture.Events);
        Assert.DoesNotContain("activate", fixture.Events);
    }

    [Fact]
    public async Task Throw_after_committed_new_preserves_new_without_republishing_or_returning_old()
    {
        var primary = new IOException("publication acknowledgement failed");
        var fixture = new Fixture { FailureAfterPublication = primary };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.New, failure.Receipt.Ownership);
        Assert.True(failure.Receipt.OwnershipTransferred);
        Assert.Null(failure.Receipt.MaintenanceReleased);
        Assert.Single(fixture.Events, item => item == "publish");
        Assert.DoesNotContain("activate", fixture.Events);
    }

    [Fact]
    public async Task Cancellation_after_known_new_does_not_cancel_target_completion_or_roll_back()
    {
        using var cancel = new CancellationTokenSource();
        var fixture = new Fixture();
        fixture.OnStep = step => { if (step == "publish") cancel.Cancel(); };
        ManagedSpaceMigrationResult result = await fixture.RunAsync(cancel.Token);
        Assert.Equal(ManagedSpaceMigrationOutcome.Completed, result.Outcome);
        Assert.True(result.Receipt.TargetActivated);
        Assert.All(fixture.PostPublicationTokens, token => Assert.False(token.CanBeCanceled));
    }

    [Fact]
    public async Task Final_database_hash_is_observed_after_audio_and_after_all_db_calls_use_the_live_capability()
    {
        var fixture = new Fixture();
        ManagedSpaceMigrationResult result = await fixture.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(Fixture.FinalHash, result.Review.TargetDatabaseSha256);
        Assert.NotEqual(Fixture.ReboundHash, result.Review.TargetDatabaseSha256);
        Assert.Equal(Fixture.SourceHash, result.Review.SourceDatabaseSha256);
        Assert.True(fixture.Events.IndexOf("audio") < fixture.Events.IndexOf("db-final"));
        Assert.True(fixture.Events.IndexOf("release-use") < fixture.Events.IndexOf("review"));
    }

    [Fact]
    public async Task Unknown_audio_binding_is_not_silently_reported_as_migrated()
    {
        var fixture = new Fixture { AudioState = AudioRelocationTargetBindingState.PreservedUnknown };
        Assert.Equal(ManagedSpaceMigrationErrorCode.AudioBindingUnconfirmed, (await fixture.FailsAsync(TestContext.Current.CancellationToken)).Code);
        Assert.DoesNotContain("review", fixture.Events);
        Assert.DoesNotContain("publish", fixture.Events);
    }

    [Fact]
    public async Task Pending_old_cleanup_is_blocked_before_business_copy_without_rebinding_cleanup_authority()
    {
        var blocked = new UserDataRelocationDatabaseException(UserDataRelocationDatabaseErrorCode.PendingCleanup,
            "pending old operation", [new(UserDataRelocationDatabaseBlockKind.PendingCleanup, "ingest_cleanup_entries", 1)]);
        var fixture = new Fixture { FailureAt = "db-validate", Failure = blocked };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(UserDataRelocationDatabaseErrorCode.PendingCleanup, failure.Code);
        Assert.Same(blocked, failure.PrimaryFailure);
        Assert.DoesNotContain("copy", fixture.Events);
        Assert.DoesNotContain("db-rebind", fixture.Events);
        Assert.DoesNotContain("publish", fixture.Events);
    }

    [Fact]
    public async Task Captured_references_do_not_make_a_disposed_old_host_scope_an_independent_lifetime()
    {
        var fixture = new Fixture { LoseRootLifetimeOnSourceClose = true };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.IsType<ObjectDisposedException>(failure.PrimaryFailure);
        Assert.Equal(ManagedSpaceMigrationPhase.CloseSource, failure.Phase);
        Assert.DoesNotContain("create-target", fixture.Events);
        Assert.DoesNotContain("publish", fixture.Events);
    }

    [Fact]
    public async Task Target_getter_failure_closes_the_owned_use_and_target_without_losing_primary()
    {
        var primary = new IOException("supplied target getter");
        var fixture = new Fixture { TargetGetterFailure = primary };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Contains("release-use", fixture.Events);
        Assert.Contains("release-target", fixture.Events);
        Assert.Contains("release-maint", fixture.Events);
        Assert.DoesNotContain("snapshot", fixture.Events);
    }

    [Fact]
    public async Task Source_getter_failure_after_factory_create_still_closes_only_the_new_operation()
    {
        var primary = new IOException("supplied source getter");
        var fixture = new Fixture();
        fixture.SourceLease.ContextFailure = primary;
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Equal(new[] { "factory", "release-maint" }, fixture.Events);
        Assert.Equal(0, fixture.SourceLease.DisposeCount);
    }

    [Theory]
    [InlineData(
        ManagedSpaceRelocationBeginEligibility.ActiveRelocation,
        ManagedSpaceMigrationErrorCode.MaintenanceInProgress)]
    [InlineData(
        ManagedSpaceRelocationBeginEligibility.OtherWriterPresent,
        ManagedSpaceMigrationErrorCode.OtherWriterPresent)]
    [InlineData(
        ManagedSpaceRelocationBeginEligibility.SourceWriterUnavailable,
        ManagedSpaceMigrationErrorCode.SourceWriterUnavailable)]
    public async Task
        Initial_begin_conflict_is_typed_and_rejected_before_source_seal(
            ManagedSpaceRelocationBeginEligibility eligibility,
            string expectedCode)
    {
        var fixture = new Fixture
        {
            BeginEligibility = eligibility
        };

        ManagedSpaceMigrationServiceException failure =
            await fixture.FailsAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(expectedCode, failure.Code);
        Assert.Equal(
            ManagedSpaceMigrationPhase.ValidateRequest,
            failure.Phase);
        Assert.Equal(
            ["factory", "preflight", "release-maint"],
            fixture.Events);
        Assert.DoesNotContain("seal", fixture.Events);
        Assert.DoesNotContain("begin", fixture.Events);
        Assert.Equal(0, fixture.SourceLease.DisposeCount);
    }

    [Fact]
    public async Task
        Late_begin_conflict_remains_authoritative_after_preflight_and_seal()
    {
        var fixture = new Fixture
        {
            BeginConflict =
                new ManagedSpaceRelocationBeginConflictException(
                    ManagedSpaceRelocationBeginEligibility
                        .OtherWriterPresent)
        };

        ManagedSpaceMigrationServiceException failure =
            await fixture.FailsAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            ManagedSpaceMigrationErrorCode.OtherWriterPresent,
            failure.Code);
        Assert.Equal(
            ManagedSpaceMigrationPhase.BeginMaintenance,
            failure.Phase);
        Assert.Equal(
            ["factory", "preflight", "seal", "begin", "release-maint"],
            fixture.Events);
        Assert.DoesNotContain("drain", fixture.Events);
        Assert.DoesNotContain("create-target", fixture.Events);
        Assert.Equal(0, fixture.SourceLease.DisposeCount);
    }

    [Fact]
    public async Task
        Begin_preflight_read_failure_is_typed_before_source_seal()
    {
        var primary = new IOException(
            "supplied transient registry lock");
        var fixture = new Fixture
        {
            BeginPreflightFailure = primary
        };

        ManagedSpaceMigrationServiceException failure =
            await fixture.FailsAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            ManagedSpaceMigrationErrorCode.PreflightUnavailable,
            failure.Code);
        Assert.Equal(
            ManagedSpaceMigrationPhase.ValidateRequest,
            failure.Phase);
        Assert.Same(
            primary,
            failure.PrimaryFailure.InnerException);
        Assert.Equal(
            ["factory", "preflight", "release-maint"],
            fixture.Events);
        Assert.DoesNotContain("seal", fixture.Events);
    }

    [Fact]
    public async Task Whole_registry_stale_review_is_not_blindly_merged_or_retried()
    {
        var fixture = new Fixture { StaleReview = true };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Equal("space.relocation.review_stale", failure.Code);
        Assert.Single(fixture.Events, item => item == "publish");
        Assert.DoesNotContain("target-writer", fixture.Events);
    }

    [Fact]
    public async Task Review_collections_are_sealed_and_confirmation_is_only_once()
    {
        var fixture = new Fixture();
        fixture.OnReview = review =>
        {
            Assert.Throws<NotSupportedException>(() => ((IList<string>)review.AppliedMigrations)[0] = "changed");
            Assert.True(fixture.OldHostClosed);
            Assert.True(fixture.RootLifetimeActive);
        };
        await fixture.RunAsync(TestContext.Current.CancellationToken);
        Assert.Single(fixture.Events, item => item == "confirm");
    }

    [Fact]
    public async Task Ready_target_is_not_closed_to_compensate_for_later_confirmation_failure()
    {
        var primary = new IOException("acknowledgement failed");
        var fixture = new Fixture { FailureAt = "confirm-active", Failure = primary };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.New, failure.Receipt.Ownership);
        Assert.True(failure.Receipt.TargetActivated);
        Assert.DoesNotContain("close-unconfirmed-target", fixture.Events);
    }

    [Fact]
    public async Task Failed_target_start_is_joined_before_maintenance_disposal_without_old_activation()
    {
        var primary = new IOException("startup failed");
        var fixture = new Fixture { FailureAt = "activate", Failure = primary };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.New, failure.Receipt.Ownership);
        Assert.True(fixture.Events.IndexOf("close-unconfirmed-target") < fixture.Events.IndexOf("release-maint"));
        Assert.True(fixture.Events.IndexOf("close-unconfirmed-target") < fixture.Events.IndexOf("confirm-unactivated-target"));
        Assert.True(fixture.Events.IndexOf("confirm-unactivated-target") < fixture.Events.IndexOf("release-maint"));
        Assert.Null(failure.Receipt.MaintenanceReleased);
    }

    [Fact]
    public async Task Failed_target_close_does_not_confirm_unactivated_host_termination()
    {
        var primary = new IOException("startup failed");
        var closing = new IOException("target close unknown");
        var fixture = new Fixture { FailureAt = "activate", Failure = primary, UnconfirmedTargetCloseFailure = closing };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Same(closing, Assert.Single(failure.CleanupFailures));
        Assert.DoesNotContain("confirm-unactivated-target", fixture.Events);
        Assert.Null(failure.Receipt.MaintenanceReleased);
    }

    [Fact]
    public async Task An_upstream_cancellation_after_known_new_is_not_presented_as_a_cancelled_old_move()
    {
        var primary = new OperationCanceledException();
        var fixture = new Fixture { FailureAt = "activate", Failure = primary };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceMigrationErrorCode.Failed, failure.Code);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.New, failure.Receipt.Ownership);
        Assert.True(failure.Receipt.OwnershipTransferred);
        Assert.DoesNotContain("complete", fixture.Events);
    }

    [Fact]
    public async Task Cancellation_after_handoff_still_joins_the_old_host_before_releasing_the_source_guard()
    {
        using var cancel = new CancellationTokenSource();
        var fixture = new Fixture();
        fixture.OnStep = step => { if (step == "handoff") cancel.Cancel(); };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(cancel.Token);
        Assert.Equal(ManagedSpaceMigrationErrorCode.Cancelled, failure.Code);
        Assert.True(fixture.OldHostClosed);
        Assert.True(fixture.Maintenance.SourceHostClosedConfirmed);
        Assert.True(failure.Receipt.SourceHostClosed);
        Assert.Equal(1, fixture.SourceLease.DisposeCount);
        Assert.DoesNotContain("create-target", fixture.Events);
    }

    [Fact]
    public async Task An_unknown_old_host_close_retains_maintenance_and_never_creates_a_target()
    {
        var primary = new IOException("unconfirmed source termination");
        var fixture = new Fixture { FailureAt = "close-source", Failure = primary };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Null(failure.Receipt.MaintenanceReleased);
        Assert.False(failure.Receipt.SourceHostClosed);
        Assert.Equal(0, fixture.SourceLease.DisposeCount);
        Assert.DoesNotContain("create-target", fixture.Events);
    }

    [Fact]
    public async Task A_lost_handoff_acknowledgement_does_not_skip_closure_when_the_real_receipt_confirms_handoff()
    {
        var primary = new IOException("handoff acknowledgement lost");
        var fixture = new Fixture { FailureAfterHandoff = primary };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.True(fixture.OldHostClosed);
        Assert.True(fixture.Maintenance.SourceHostClosedConfirmed);
        Assert.True(failure.Receipt.MaintenanceReleased);
        Assert.Equal(1, fixture.SourceLease.DisposeCount);
        Assert.DoesNotContain("create-target", fixture.Events);
    }

    [Fact]
    public async Task Host_close_without_private_confirmation_is_not_reported_as_confirmed_closure()
    {
        var primary = new IOException("closure acknowledgement unknown");
        var fixture = new Fixture { FailureAt = "source-closed", Failure = primary };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.True(fixture.OldHostClosed);
        Assert.NotEqual(true, failure.Receipt.SourceHostClosed);
        Assert.Null(failure.Receipt.MaintenanceReleased);
        Assert.Single(fixture.Events, item => item == "source-closed");
        Assert.DoesNotContain("create-target", fixture.Events);
    }

    [Fact]
    public async Task Cleanup_only_cancellation_is_a_release_failure_not_user_cancellation()
    {
        var cleanup = new OperationCanceledException();
        var fixture = new Fixture { MaintenanceCloseFailure = cleanup };
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceMigrationErrorCode.Failed, failure.Code);
        Assert.Equal(ManagedSpaceMigrationPhase.ReleaseOperation, failure.Phase);
        Assert.Same(cleanup, failure.PrimaryFailure);
        Assert.True(failure.Receipt.TargetActivated);
    }

    [Fact]
    public async Task Invalid_request_has_no_seal_or_operation_effect()
    {
        var fixture = new Fixture();
        ManagedSpaceMigrationServiceException failure = await Assert.ThrowsAsync<ManagedSpaceMigrationServiceException>(() =>
            fixture.Service().RelocateAsync(new(@"T:\not-created-parent", ".."), fixture.ConfirmAsync,
                TestContext.Current.CancellationToken));
        Assert.Equal(ManagedSpaceMigrationErrorCode.InvalidRequest, failure.Code);
        Assert.Empty(fixture.Events);
    }

    [Fact]
    public async Task Already_cancelled_caller_has_no_effect()
    {
        var fixture = new Fixture();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.RunAsync(cancel.Token));
        Assert.Empty(fixture.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ready_observer_failure_retains_facts_without_unactivated_rollback(bool differentLeaseInstance)
    {
        var fixture = new Fixture { FailureAt = "activate" };
        var primary = new OperationCanceledException("supplied Ready observer failure");
        var cleanup = new IOException("supplied observer cleanup");
        var ready = new ManagedSpaceMigrationHostReadyException(
            differentLeaseInstance ? new Lease(fixture.TargetContext) : fixture.TargetLease, primary, [cleanup]);
        fixture.Failure = ready;
        ManagedSpaceMigrationServiceException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Same(ready, failure.HostReadyFailure);
        Assert.Contains(cleanup, failure.CleanupFailures);
        Assert.Equal(ManagedSpaceMigrationErrorCode.Failed, failure.Code);
        Assert.Equal<bool?>(differentLeaseInstance ? null : true, failure.Receipt.TargetActivated);
        Assert.Null(failure.Receipt.MaintenanceReleased);
        Assert.DoesNotContain("close-unconfirmed-target", fixture.Events);
        Assert.DoesNotContain("confirm-unactivated-target", fixture.Events);
        Assert.DoesNotContain("confirm-active", fixture.Events);
        Assert.DoesNotContain("complete", fixture.Events);
        Assert.Equal(0, fixture.TargetLease.DisposeCount);
    }

    private sealed class Fixture : IManagedSpaceMigrationHost, IManagedSpaceRelocationMaintenanceFactory,
        IUserDataRelocationDatabaseSnapshotter, IUserDataRelocationDatabaseRebinder, IAudioRelocationTargetBinder
    {
        public const string SourceHash = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        public const string ReboundHash = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
        public const string FinalHash = "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";
        public const string InventoryHash = "DDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDD";
        public const string DescriptorHash = "EEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEEE";
        public const string RegistryHash = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF";
        public readonly List<string> Events = [];
        public readonly List<CancellationToken> PostPublicationTokens = [];
        public readonly SpaceContext SourceContext, TargetContext;
        public readonly Lease SourceLease, TargetLease;
        public readonly Maintenance Maintenance;
        public readonly Target Target;
        public readonly Use Use;
        public bool RootLifetimeActive = true, OldHostClosed, Detached;
        public bool LoseRootLifetimeOnSourceClose, WrongDrainReference, StaleReview;
        public ManagedSpaceRelocationBeginEligibility BeginEligibility =
            ManagedSpaceRelocationBeginEligibility.Ready;
        public Exception? BeginPreflightFailure;
        public Exception? BeginConflict;
        public string? FailureAt;
        public Exception Failure = new IOException("supplied failure");
        public Exception? TargetGetterFailure, FailureAfterPublication, FailureAfterHandoff, UseCloseFailure, MaintenanceCloseFailure,
            UnconfirmedTargetCloseFailure;
        public ManagedSpaceMigrationDecision Decision = ManagedSpaceMigrationDecision.Confirm;
        public ManagedSpaceMigrationQuiescenceState Quiescence = ManagedSpaceMigrationQuiescenceState.Confirmed;
        public IReadOnlyList<string> UnconfirmedResources = [];
        public ManagedSpaceMaintenanceOwnership Publication = ManagedSpaceMaintenanceOwnership.New;
        public AudioRelocationTargetBindingState AudioState = AudioRelocationTargetBindingState.Rebound;
        public Action<string>? OnStep;
        public Action<ManagedSpaceMigrationReview>? OnReview;

        public Fixture()
        {
            var id = new SpaceId(Guid.NewGuid());
            SourceContext = Context(id, 1, '1', @"T:\not-created-source");
            TargetContext = Context(id, 2, '2', @"T:\not-created-target");
            SourceLease = new(SourceContext);
            TargetLease = new(TargetContext);
            Maintenance = new(this);
            Target = new(this);
            Use = new(this);
        }
        private static SpaceContext Context(SpaceId id, ulong volume, char file, string path) =>
            new(new SpaceDescriptor(id, "fixture"), new RootIdentitySnapshot(new(volume, new string(file, 32)), path, [], false), DescriptorHash);
        public ManagedSpaceMigrationService Service() => new(this, this, this, this, this);
        public Task<ManagedSpaceMigrationResult> RunAsync(CancellationToken token = default) => Service().RelocateAsync(
            new(@"T:\not-created-parent", "target"), ConfirmAsync, token);
        public Task<ManagedSpaceMigrationServiceException> FailsAsync(CancellationToken token = default) =>
            Assert.ThrowsAsync<ManagedSpaceMigrationServiceException>(() => RunAsync(token));
        public void Step(string name)
        {
            Events.Add(name); OnStep?.Invoke(name);
            if (FailureAt == name) throw Failure;
        }
        public Task<ManagedSpaceMigrationDecision> ConfirmAsync(ManagedSpaceMigrationReview review, CancellationToken token)
        {
            Step("confirm"); OnReview?.Invoke(review); return Task.FromResult(Decision);
        }
        public void EnsureMaintenanceLifetimeActive()
        {
            if (!RootLifetimeActive) throw new ObjectDisposedException("supplied old Host scope");
        }
        IRootClaimLease IManagedSpaceMigrationHost.SourceLease => SourceLease;
        public Task SealSourceAdmissionAsync(CancellationToken token) { Step("seal"); return Task.CompletedTask; }
        public Task<ManagedSpaceMigrationQuiescence> DrainSourceAsync(CancellationToken token)
        {
            Step("drain");
            RootClaimLeaseReference reference = WrongDrainReference
                ? new(Guid.NewGuid(), Guid.NewGuid(), SourceContext.SpaceId, SourceContext.DataRoot.Identity) : SourceLease.Reference;
            return Task.FromResult(new ManagedSpaceMigrationQuiescence(reference, Quiescence, UnconfirmedResources));
        }
        public Task AcknowledgeSourceHandoffAsync(IRootClaimLease source, CancellationToken token)
        {
            Step("ack"); token.ThrowIfCancellationRequested();
            Assert.Same(SourceLease, source); Assert.True(Maintenance.HandedOff); Detached = true;
            return Task.CompletedTask;
        }
        public Task CloseSourceAsync(CancellationToken token)
        {
            Step("close-source"); token.ThrowIfCancellationRequested();
            Assert.True(Detached); Assert.Equal(0, SourceLease.DisposeCount);
            OldHostClosed = true;
            if (LoseRootLifetimeOnSourceClose) RootLifetimeActive = false;
            return Task.CompletedTask;
        }
        public Task ActivateTargetAsync(IRootClaimLease target, CancellationToken token)
        {
            PostPublicationTokens.Add(token); Assert.Same(TargetLease, target); Assert.Equal(0, SourceLease.DisposeCount);
            Step("activate"); return Task.CompletedTask;
        }
        public Task CloseUnconfirmedTargetAsync(CancellationToken token)
        {
            Step("close-unconfirmed-target");
            if (UnconfirmedTargetCloseFailure is not null) throw UnconfirmedTargetCloseFailure;
            TargetLease.Dispose(); return Task.CompletedTask;
        }
        public IManagedSpaceRelocationMaintenance Create(IRootClaimLease source, ManagedSpaceRelocationIntent intent)
        {
            Step("factory"); Assert.Same(SourceLease, source); return Maintenance;
        }
        private void CheckUse(IManagedSpaceMaintenanceUse use, IManagedSpaceRelocationTarget target)
        {
            Assert.Same(Use, use); Assert.Same(Target, target); use.EnsureActive(); Assert.True(OldHostClosed);
        }
        public Task<ManagedSpaceRelocationDatabaseFacts> CaptureAsync(IManagedSpaceMaintenanceUse use,
            IManagedSpaceRelocationTarget target, CancellationToken token)
        {
            CheckUse(use, target); Step("snapshot");
            return Task.FromResult(new ManagedSpaceRelocationDatabaseFacts(4096, SourceHash, 4096, SourceHash, ["migration-1"]));
        }
        public Task<ManagedSpaceRelocationDatabaseFacts> ObserveFinalAsync(IManagedSpaceMaintenanceUse use,
            IManagedSpaceRelocationTarget target, ManagedSpaceRelocationDatabaseFacts source, CancellationToken token)
        {
            CheckUse(use, target); Step("db-final");
            return Task.FromResult(source with { TargetDatabaseSha256 = FinalHash });
        }
        public Task ValidateAsync(IManagedSpaceMaintenanceUse use, IManagedSpaceRelocationTarget target,
            UserDataRelocationDatabaseRebindRequest request, CancellationToken token)
        {
            CheckUse(use, target); Step("db-validate"); return Task.CompletedTask;
        }
        public Task<UserDataRelocationDatabaseRebindResult> RebindAsync(IManagedSpaceMaintenanceUse use,
            IManagedSpaceRelocationTarget target, UserDataRelocationDatabaseRebindRequest request, CancellationToken token)
        {
            CheckUse(use, target); Step("db-rebind");
            Assert.Contains("library\u001fasset.bin", request.AvailableOriginalIdentities);
            return Task.FromResult(new UserDataRelocationDatabaseRebindResult(1, 1, 0, 1, 0, 0, 0, 4096, ReboundHash, ["migration-1"]));
        }
        public Task<AudioRelocationTargetBindingResult> RebindIfPresentAsync(IManagedSpaceMaintenanceUse use,
            IManagedSpaceRelocationTarget target, CancellationToken token)
        {
            CheckUse(use, target); Step("audio"); return Task.FromResult(new AudioRelocationTargetBindingResult(AudioState, 1, 2, 0));
        }
    }

    private sealed class Maintenance(Fixture owner)
        : IManagedSpaceRelocationMaintenance,
          IManagedSpaceRelocationBeginPreflight
    {
        public Guid MigrationId { get; } = Guid.NewGuid();
        public Guid Epoch { get; } = Guid.NewGuid();
        public SpaceContext SourceContext => owner.SourceContext;
        public ManagedSpaceMaintenancePurpose Purpose => ManagedSpaceMaintenancePurpose.Relocate;
        public long ExpectedRegistryGeneration => 7;
        public string ExpectedRegistryRawSha256 => Fixture.RegistryHash;
        public ManagedSpaceMaintenanceOwnership Ownership = ManagedSpaceMaintenanceOwnership.Old;
        public bool HandedOff, SourceHostClosedConfirmed, Created, Activated;
        public bool? Released, Finalized;
        public ValueTask<ManagedSpaceRelocationBeginEligibility>
            InspectBeginEligibilityAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            owner.Step("preflight");
            if (owner.BeginPreflightFailure is { } failure)
                throw failure;
            return ValueTask.FromResult(owner.BeginEligibility);
        }
        public ValueTask BeginAsync(CancellationToken token)
        {
            owner.Step("begin");
            Exception? conflict = owner.BeginConflict;
            if (conflict is not null)
                throw conflict;
            return ValueTask.CompletedTask;
        }
        public ValueTask HandoffDrainedSourceAsync(CancellationToken token)
        {
            owner.Step("handoff"); HandedOff = true;
            if (owner.FailureAfterHandoff is not null) throw owner.FailureAfterHandoff;
            return ValueTask.CompletedTask;
        }
        public ValueTask ConfirmSourceHostClosedAsync(IRootClaimLease source, CancellationToken token)
        {
            owner.Step("source-closed"); Assert.Same(owner.SourceLease, source);
            Assert.True(HandedOff); Assert.True(owner.Detached); Assert.True(owner.OldHostClosed);
            SourceHostClosedConfirmed = true; return ValueTask.CompletedTask;
        }
        public ValueTask<IManagedSpaceRelocationTarget> CreateTargetAsync(CancellationToken token)
        {
            owner.Step("create-target"); Created = true;
            return ValueTask.FromResult<IManagedSpaceRelocationTarget>(owner.Target);
        }
        public ValueTask<ManagedSpaceRelocationCopyResult> CopyAndVerifyFilesAsync(CancellationToken token)
        {
            owner.Step("copy");
            return ValueTask.FromResult(new ManagedSpaceRelocationCopyResult(Fixture.InventoryHash, 1, 16,
                [owner.TargetContext.DataRoot.CanonicalPath], new HashSet<string>(StringComparer.Ordinal) { "library\u001fasset.bin" }));
        }
        public ValueTask<ManagedSpaceOwnershipTransferFacts> CreateReviewAsync(ManagedSpaceRelocationDatabaseFacts db, CancellationToken token)
        {
            owner.Step("review"); Assert.True(owner.Use.Released); Assert.True(owner.Target.Released);
            return ValueTask.FromResult(new ManagedSpaceOwnershipTransferFacts(MigrationId, owner.SourceContext.SpaceId,
                owner.SourceContext.DataRoot, owner.TargetContext.DataRoot, Fixture.DescriptorHash, Fixture.DescriptorHash,
                7, Fixture.RegistryHash, Fixture.InventoryHash, db.SourceDatabaseLength, db.SourceDatabaseSha256,
                db.TargetDatabaseLength, db.TargetDatabaseSha256, db.AppliedMigrations, Epoch));
        }
        public ValueTask<ManagedSpaceOwnershipTransferReceipt> PublishOwnershipAsync(ManagedSpaceOwnershipTransferFacts facts, CancellationToken token)
        {
            owner.Step("publish");
            if (owner.StaleReview)
                throw new SpacesFailureAggregateException(new SpacesFailureFacts(new InvalidDataException("supplied stale review"), [],
                    SpacesFailurePhase.OperationPromotion, "space.relocation.review_stale", "space.relocation.review_stale"));
            Ownership = owner.Publication;
            if (owner.FailureAfterPublication is not null) throw owner.FailureAfterPublication;
            return ValueTask.FromResult(new ManagedSpaceOwnershipTransferReceipt(Ownership, 8, Fixture.RegistryHash,
                [owner.TargetContext.DataRoot.CanonicalPath]));
        }
        public ValueTask<IRootClaimLease> CreateTargetWriterLeaseAsync(CancellationToken token)
        {
            owner.PostPublicationTokens.Add(token); owner.Step("target-writer"); Assert.Equal(ManagedSpaceMaintenanceOwnership.New, Ownership);
            return ValueTask.FromResult<IRootClaimLease>(owner.TargetLease);
        }
        public ValueTask ConfirmActivatedAsync(IRootClaimLease lease, CancellationToken token)
        {
            owner.PostPublicationTokens.Add(token); owner.Step("confirm-active"); Assert.Same(owner.TargetLease, lease);
            Activated = true; return ValueTask.CompletedTask;
        }
        public ValueTask ConfirmUnactivatedTargetHostClosedAsync(IRootClaimLease lease, CancellationToken token)
        {
            owner.Step("confirm-unactivated-target"); Assert.Same(owner.TargetLease, lease);
            Assert.Equal(1, owner.TargetLease.DisposeCount); return ValueTask.CompletedTask;
        }
        public ValueTask CompleteAsync(CancellationToken token)
        {
            owner.PostPublicationTokens.Add(token); owner.Step("complete"); Finalized = true; return ValueTask.CompletedTask;
        }
        public ManagedSpaceMaintenanceReceipt ReadReceipt() => new(MigrationId, Ownership, owner.SourceContext,
            Created ? owner.TargetContext : null, HandedOff, HandedOff,
            owner.Target.Released && owner.Use.Released && owner.UseCloseFailure is null ? true : null,
            Activated, Released, Finalized, Created ? [owner.TargetContext.DataRoot.CanonicalPath] : [], SourceHostClosedConfirmed);
        public ValueTask DisposeAsync()
        {
            owner.Step("release-maint");
            if (owner.MaintenanceCloseFailure is not null) throw owner.MaintenanceCloseFailure;
            if (Ownership is ManagedSpaceMaintenanceOwnership.Missing or ManagedSpaceMaintenanceOwnership.Unknown
                || Ownership == ManagedSpaceMaintenanceOwnership.New && !Activated || owner.UseCloseFailure is not null
                || HandedOff && !SourceHostClosedConfirmed)
            { Released = null; return ValueTask.CompletedTask; }
            Released = true; Finalized = true;
            if (HandedOff) owner.SourceLease.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Target(Fixture owner) : IManagedSpaceRelocationTarget
    {
        public bool Released;
        public Guid MigrationId => owner.Maintenance.MigrationId;
        public SpaceId SpaceId => owner.SourceContext.SpaceId;
        public SpaceContext SourceContext => owner.SourceContext;
        public SpaceContext TargetContext => owner.TargetGetterFailure is null ? owner.TargetContext : throw owner.TargetGetterFailure;
        public string SourceDatabasePath => @"T:\not-created-source\database\space.db";
        public string OwnedStagedDatabasePath => @"T:\not-created-target\database\space.db";
        public IManagedSpaceMaintenanceUse RetainUse() { owner.Step("retain-use"); return owner.Use; }
        public ValueTask DisposeAsync() { owner.Step("release-target"); Released = true; return ValueTask.CompletedTask; }
    }

    private sealed class Use(Fixture owner) : IManagedSpaceMaintenanceUse
    {
        public bool Released;
        public Guid MigrationId => owner.Maintenance.MigrationId;
        public void EnsureActive() { if (Released) throw new ObjectDisposedException("fake use"); }
        public ValueTask DisposeAsync()
        {
            owner.Step("release-use"); Released = true;
            if (owner.UseCloseFailure is not null) throw owner.UseCloseFailure;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Lease : IRootClaimLease
    {
        private readonly SpaceContext _context;
        public int DisposeCount;
        public Exception? ContextFailure;
        public Lease(SpaceContext context)
        {
            _context = context;
            Reference = new(Guid.NewGuid(), Guid.NewGuid(), context.SpaceId, context.DataRoot.Identity);
        }
        public SpaceContext Context => ContextFailure is null ? _context : throw ContextFailure;
        public RootClaimLeaseReference Reference { get; }
        public void Dispose() { if (DisposeCount == 0) DisposeCount++; }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
