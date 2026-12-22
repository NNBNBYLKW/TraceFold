using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Migration;

/// <summary>Fake private capabilities and metadata only; no normal source Host, namespace, SQLite or OS proof.</summary>
public sealed class ManagedSpaceMigrationRecoveryServiceTests
{
    [Fact]
    public void Construction_does_not_list_admit_or_activate()
    {
        var fixture = new Fixture();
        _ = fixture.Service();
        Assert.Empty(fixture.Events);
    }

    [Fact]
    public async Task Discovery_is_a_current_namespace_selection_and_never_recovery_admission()
    {
        var fixture = new Fixture();
        IReadOnlyList<ManagedSpaceRelocationRecoverySummary> rows = await fixture.Service().ListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(fixture.MigrationId, Assert.Single(rows).MigrationId);
        Assert.Equal(new[] { "list" }, fixture.Events);
        Assert.DoesNotContain("begin", fixture.Events);
    }

    [Fact]
    public async Task Discovery_failure_is_not_an_empty_success()
    {
        var primary = new IOException("supplied namespace failure");
        var fixture = new Fixture { FailureAt = "list", Failure = primary };
        ManagedSpaceMigrationRecoveryException failure = await Assert.ThrowsAsync<ManagedSpaceMigrationRecoveryException>(() =>
            fixture.Service().ListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(ManagedSpaceMigrationRecoveryErrorCode.DiscoveryFailed, failure.Code);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.Unknown, failure.Receipt.Migration.Ownership);
    }

    [Fact]
    public async Task Fresh_old_can_resume_to_target_without_a_normal_source_host_or_ordinary_acquire()
    {
        var fixture = new Fixture();
        ManagedSpaceMigrationRecoveryResult result = await fixture.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceMigrationRecoveryOutcome.TargetActivated, result.Outcome);
        Assert.Equal(new[] { "factory", "begin", "revalidate", "data", "retain", "verify", "release-use", "release-data",
            "review", "reobserve", "resume-old-target", "revalidate", "data", "retain", "verify", "release-use", "release-data",
            "writer", "activate-target", "confirm", "complete", "release" }, fixture.Events);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.New, result.Receipt.Migration.Ownership);
        Assert.True(result.Receipt.CheckpointValidated);
        Assert.True(result.Receipt.RecoveryReleased);
        Assert.True(result.Receipt.Migration.TargetActivated);
        Assert.True(result.Receipt.Migration.JournalFinalized);
        Assert.Null(result.Receipt.Migration.SourceDrained);
        Assert.Null(result.Receipt.Migration.SourceLeaseReleased);
        Assert.Null(result.Receipt.Migration.MaintenanceReleased);
        Assert.Equal(fixture.SpaceId, result.Review.SourceContext!.SpaceId);
    }

    [Fact]
    public async Task Fresh_old_without_target_can_explicitly_reopen_source_without_fabricating_target_facts()
    {
        var fixture = new Fixture { HasTarget = false, Decision = ManagedSpaceMigrationRecoveryDecision.ReopenSource };
        ManagedSpaceMigrationRecoveryResult result = await fixture.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceMigrationRecoveryOutcome.SourceActivated, result.Outcome);
        Assert.Null(result.Review.Binding);
        Assert.Null(result.Review.TargetContext);
        Assert.True(result.Receipt.SourceActivated);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.Old, result.Receipt.Migration.Ownership);
        Assert.Contains("resume-old-source", fixture.Events);
        Assert.DoesNotContain("activate-target", fixture.Events);
        Assert.DoesNotContain("resume-new", fixture.Events);
        Assert.Null(fixture.VerifiedSourceLengths[0]);
        Assert.Empty(fixture.VerifiedMigrations[0]);
        Assert.Equal(4096, fixture.VerifiedSourceLengths[^1]);
        Assert.Equal(new[] { "migration-1" }, fixture.VerifiedMigrations[^1]);
    }

    [Fact]
    public async Task Early_old_without_artifacts_cannot_resume_target_by_fabricating_initial_database_facts()
    {
        var fixture = new Fixture { HasTarget = false };
        await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Null(fixture.VerifiedSourceLengths[0]);
        Assert.DoesNotContain("resume-old-target", fixture.Events);
        Assert.DoesNotContain("writer", fixture.Events);
    }

    [Fact]
    public async Task Newly_required_aborted_source_snapshot_is_verified_before_source_writer_creation()
    {
        var fixture = new Fixture { HasTarget = false, Decision = ManagedSpaceMigrationRecoveryDecision.ReopenSource,
            WrongEvidenceAfterResume = true };
        await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Null(fixture.VerifiedSourceLengths[0]);
        Assert.Equal(4096, fixture.VerifiedSourceLengths[^1]);
        Assert.DoesNotContain("writer", fixture.Events);
        Assert.DoesNotContain("activate-source", fixture.Events);
    }

    [Fact]
    public async Task Fresh_new_only_finalizes_and_activates_target_without_old_publication()
    {
        var fixture = new Fixture { Ownership = ManagedSpaceMaintenanceOwnership.New };
        ManagedSpaceMigrationRecoveryResult result = await fixture.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceMigrationRecoveryOutcome.TargetActivated, result.Outcome);
        Assert.Contains("resume-new", fixture.Events);
        Assert.DoesNotContain("resume-old-target", fixture.Events);
        Assert.DoesNotContain("resume-old-source", fixture.Events);
        Assert.DoesNotContain("activate-source", fixture.Events);
    }

    [Theory]
    [InlineData(ManagedSpaceMaintenanceOwnership.Old)]
    [InlineData(ManagedSpaceMaintenanceOwnership.New)]
    public async Task Wrong_current_owner_writer_is_not_activated_or_confirmed(ManagedSpaceMaintenanceOwnership ownership)
    {
        var fixture = new Fixture { Ownership = ownership, WrongOwnerWriter = true,
            Decision = ownership == ManagedSpaceMaintenanceOwnership.Old
                ? ManagedSpaceMigrationRecoveryDecision.ReopenSource : ManagedSpaceMigrationRecoveryDecision.ResumeTarget };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceMigrationRecoveryErrorCode.OwnershipUnconfirmed, failure.Code);
        Assert.Equal(ownership, failure.Receipt.Migration.Ownership);
        Assert.DoesNotContain("activate-source", fixture.Events);
        Assert.DoesNotContain("activate-target", fixture.Events);
        Assert.DoesNotContain("confirm", fixture.Events);
        Assert.DoesNotContain("complete", fixture.Events);
        Assert.DoesNotContain("close-host", fixture.Events);
    }

    [Fact]
    public async Task New_cannot_be_redirected_to_source_by_a_reopen_decision()
    {
        var fixture = new Fixture { Ownership = ManagedSpaceMaintenanceOwnership.New,
            Decision = ManagedSpaceMigrationRecoveryDecision.ReopenSource };
        Assert.Equal(ManagedSpaceMigrationRecoveryErrorCode.DecisionInvalid, (await fixture.FailsAsync(TestContext.Current.CancellationToken)).Code);
        Assert.DoesNotContain("writer", fixture.Events);
        Assert.DoesNotContain("activate-source", fixture.Events);
    }

    [Theory]
    [InlineData(ManagedSpaceMaintenanceOwnership.Missing)]
    [InlineData(ManagedSpaceMaintenanceOwnership.Unknown)]
    public async Task Missing_or_unknown_ownership_never_reaches_review_or_activation(ManagedSpaceMaintenanceOwnership ownership)
    {
        var fixture = new Fixture { Ownership = ownership };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ownership, failure.Receipt.Migration.Ownership);
        Assert.DoesNotContain("review", fixture.Events);
        Assert.DoesNotContain("writer", fixture.Events);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task Unconfirmed_old_io_does_not_become_true_because_a_selector_or_cap_object_exists(bool? closed)
    {
        var fixture = new Fixture { SourceClosed = closed };
        await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("review", fixture.Events);
        Assert.DoesNotContain("writer", fixture.Events);
    }

    [Fact]
    public async Task A_live_foreign_admission_block_preserves_the_typed_primary_and_does_not_adopt_roots()
    {
        var fixture = new Fixture();
        var native = new ManagedSpaceRelocationRecoveryException(ManagedSpaceRecoveryErrorCode.LiveForeignWriter,
            fixture.Selector(), null, true, blocks: [new(ManagedSpaceRecoveryErrorCode.LiveForeignWriter, "supplied")]);
        fixture.FailureAt = "begin"; fixture.Failure = native;
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceRecoveryErrorCode.LiveForeignWriter, failure.Code);
        Assert.Same(native, failure.PrimaryFailure);
        Assert.Single(native.Blocks);
        Assert.DoesNotContain("data", fixture.Events);
        Assert.DoesNotContain("writer", fixture.Events);
    }

    [Fact]
    public async Task Different_registered_epoch_cannot_be_silently_rebound_to_this_request()
    {
        var fixture = new Fixture { WrongSelectedEpoch = true };
        await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("data", fixture.Events);
        Assert.DoesNotContain("review", fixture.Events);
    }

    [Fact]
    public async Task Database_verification_requires_the_same_live_recovery_use_and_matching_checkpoint_evidence()
    {
        var fixture = new Fixture { WrongDatabaseEvidence = true };
        await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Contains("verify", fixture.Events);
        Assert.Contains("release-use", fixture.Events);
        Assert.Contains("release-data", fixture.Events);
        Assert.DoesNotContain("review", fixture.Events);
    }

    [Fact]
    public async Task A_data_getter_failure_after_ownership_is_taken_still_closes_the_use_and_data()
    {
        var primary = new IOException("supplied getter");
        var fixture = new Fixture { DataGetterFailure = primary };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Contains("release-use", fixture.Events);
        Assert.Contains("release-data", fixture.Events);
        Assert.Contains("release", fixture.Events);
    }

    [Fact]
    public async Task Whole_registry_change_after_review_is_not_implicitly_merged_or_retried()
    {
        var fixture = new Fixture { StaleAfterReview = true };
        await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Single(fixture.Events, item => item == "review");
        Assert.DoesNotContain("resume-old-target", fixture.Events);
        Assert.DoesNotContain("writer", fixture.Events);
    }

    [Fact]
    public async Task Unknown_publication_preserves_unknown_and_never_opens_either_root()
    {
        var fixture = new Fixture { UnknownPublication = true };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.Unknown, failure.Receipt.Migration.Ownership);
        Assert.DoesNotContain("writer", fixture.Events);
        Assert.DoesNotContain("activate-source", fixture.Events);
        Assert.DoesNotContain("activate-target", fixture.Events);
    }

    [Fact]
    public async Task Exception_after_new_does_not_become_old_or_trigger_a_second_publication()
    {
        var primary = new IOException("supplied publication acknowledgement failure");
        var fixture = new Fixture { AfterResumeFailure = primary };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.New, failure.Receipt.Migration.Ownership);
        Assert.True(failure.Receipt.Migration.OwnershipTransferred);
        Assert.Single(fixture.Events, item => item == "resume-old-target");
        Assert.DoesNotContain("activate-source", fixture.Events);
    }

    [Fact]
    public async Task Cancellation_error_after_observed_new_is_not_presented_as_an_old_move_cancellation()
    {
        var fixture = new Fixture { AfterResumeFailure = new OperationCanceledException() };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceMigrationRecoveryErrorCode.Failed, failure.Code);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.New, failure.Receipt.Migration.Ownership);
        Assert.True(failure.Receipt.Migration.OwnershipTransferred);
        Assert.DoesNotContain("activate-source", fixture.Events);
    }

    [Fact]
    public async Task Changed_payload_evidence_after_the_committed_action_cannot_silently_replace_reviewed_data()
    {
        var fixture = new Fixture { ChangeDatabaseAfterResume = true };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceMigrationRecoveryErrorCode.CheckpointUnconfirmed, failure.Code);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.New, failure.Receipt.Migration.Ownership);
        Assert.DoesNotContain("writer", fixture.Events);
    }

    [Fact]
    public async Task Caller_cancel_after_committed_recovery_action_does_not_abandon_new_activation()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var fixture = new Fixture();
        fixture.OnStep = step => { if (step == "resume-old-target") cancel.Cancel(); };
        ManagedSpaceMigrationRecoveryResult result = await fixture.RunAsync(cancel.Token);
        Assert.Equal(ManagedSpaceMigrationRecoveryOutcome.TargetActivated, result.Outcome);
        Assert.All(fixture.FinalTokens, token => Assert.False(token.CanBeCanceled));
    }

    [Fact]
    public async Task Failed_recovered_host_is_joined_before_remaining_recovery_cleanup()
    {
        var fixture = new Fixture { FailureAt = "activate-target" };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(fixture.Failure, failure.PrimaryFailure);
        Assert.True(fixture.Events.IndexOf("close-host") < fixture.Events.IndexOf("release"));
        Assert.True(fixture.Events.IndexOf("close-host") < fixture.Events.IndexOf("confirm-unactivated"));
        Assert.True(fixture.Events.IndexOf("confirm-unactivated") < fixture.Events.IndexOf("release"));
    }

    [Fact]
    public async Task Unconfirmed_recovered_host_close_never_sends_a_positive_close_confirmation()
    {
        var closing = new IOException("recovered host close unknown");
        var fixture = new Fixture { FailureAt = "activate-target", HostCloseFailure = closing };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(fixture.Failure, failure.PrimaryFailure);
        Assert.Same(closing, Assert.Single(failure.CleanupFailures));
        Assert.DoesNotContain("confirm-unactivated", fixture.Events);
    }

    [Fact]
    public async Task Ready_host_is_not_closed_to_compensate_for_a_later_ack_failure()
    {
        var fixture = new Fixture { FailureAt = "confirm" };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.True(failure.Receipt.Migration.TargetActivated);
        Assert.DoesNotContain("close-host", fixture.Events);
    }

    [Fact]
    public async Task Cleanup_cancellation_does_not_relabel_a_real_primary_failure_or_erase_receipts()
    {
        var cleanup = new OperationCanceledException();
        var fixture = new Fixture { FailureAt = "verify", CloseFailure = cleanup };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(fixture.Failure, failure.PrimaryFailure);
        Assert.Same(cleanup, Assert.Single(failure.CleanupFailures));
        Assert.Equal(ManagedSpaceMigrationRecoveryErrorCode.Failed, failure.Code);
    }

    [Fact]
    public async Task Already_cancelled_request_has_no_discovery_or_recovery_effect()
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        var fixture = new Fixture();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.RunAsync(cancel.Token));
        Assert.Empty(fixture.Events);
    }

    [Theory]
    [InlineData(ManagedSpaceRelocationCheckpoint.SourceDrained)]
    [InlineData(ManagedSpaceRelocationCheckpoint.TargetCreated)]
    [InlineData(ManagedSpaceRelocationCheckpoint.SnapshotFixed)]
    public async Task Early_old_prepares_the_owned_child_and_reviews_actual_final_database_before_publication(
        ManagedSpaceRelocationCheckpoint checkpoint)
    {
        var fixture = new Fixture { EnableChild = true, InitialCheckpoint = checkpoint,
            HasTarget = checkpoint != ManagedSpaceRelocationCheckpoint.SourceDrained };
        ManagedSpaceMigrationRecoveryResult result = await fixture.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceMigrationRecoveryOutcome.TargetActivated, result.Outcome);
        Assert.Equal(2, fixture.Reviews.Count);
        Assert.Null(fixture.Reviews[0].Binding);
        ManagedSpaceMigrationReview binding = Assert.IsType<ManagedSpaceMigrationReview>(result.Review.Binding);
        Assert.Equal(12288, binding.TargetDatabaseLength);
        Assert.Equal(Fixture.ChildFinalHash, binding.TargetDatabaseSha256);
        Assert.Equal(Fixture.SourceHash, binding.SourceDatabaseSha256);
        Assert.True(result.Receipt.Migration.TargetWritersClosed);
        Assert.True(result.Receipt.RecoveryReleased);
        string[] sequence = ["child-prepare", "child-target", "child-retain", "child-validate", "child-copy",
            "child-rebind", "child-audio", "child-final", "child-release-use", "child-release-target",
            "child-create-review", "child-publish", "child-release", "writer", "activate-target", "complete", "release"];
        for (int index = 1; index < sequence.Length; index++)
            Assert.True(fixture.Events.IndexOf(sequence[index - 1]) < fixture.Events.IndexOf(sequence[index]));
        Assert.Equal<long?>(checkpoint == ManagedSpaceRelocationCheckpoint.SnapshotFixed ? 4096L : null,
            fixture.VerifiedSourceLengths[0]);
        Assert.DoesNotContain("capture-source", fixture.Events);
        Assert.DoesNotContain("capture-target", fixture.Events);
        Assert.DoesNotContain("child-begin", fixture.Events);
        Assert.DoesNotContain("resume-old-target", fixture.Events);
    }

    [Fact]
    public async Task Final_child_review_can_explicitly_select_source_after_child_work_is_closed()
    {
        var fixture = new Fixture { EnableChild = true, HasTarget = false,
            FinalDecision = ManagedSpaceMigrationRecoveryDecision.ReopenSource };
        ManagedSpaceMigrationRecoveryResult result = await fixture.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceMigrationRecoveryOutcome.SourceActivated, result.Outcome);
        Assert.True(fixture.Events.IndexOf("child-release") < fixture.Events.IndexOf("resume-old-source"));
        Assert.DoesNotContain("child-publish", fixture.Events);
        Assert.DoesNotContain("activate-target", fixture.Events);
        Assert.True(result.Receipt.SourceActivated);
    }

    [Fact]
    public async Task An_unknown_final_child_decision_cannot_publish_the_first_continuation_choice()
    {
        var fixture = new Fixture { EnableChild = true, HasTarget = false,
            FinalDecision = ManagedSpaceMigrationRecoveryDecision.Unknown };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ManagedSpaceMigrationRecoveryErrorCode.DecisionInvalid, failure.Code);
        Assert.Equal(2, fixture.Reviews.Count);
        Assert.DoesNotContain("child-publish", fixture.Events);
        Assert.DoesNotContain("writer", fixture.Events);
        Assert.Contains("child-release", fixture.Events);
    }

    [Theory]
    [InlineData("child-copy")]
    [InlineData("child-rebind")]
    [InlineData("child-audio")]
    [InlineData("child-final")]
    [InlineData("child-create-review")]
    public async Task Child_preparation_failure_preserves_primary_and_closes_only_work_before_parent_release(string step)
    {
        var fixture = new Fixture { EnableChild = true, HasTarget = false, FailureAt = step };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(fixture.Failure, failure.PrimaryFailure);
        Assert.DoesNotContain("child-publish", fixture.Events);
        Assert.DoesNotContain("writer", fixture.Events);
        Assert.Contains("child-release-use", fixture.Events);
        Assert.Contains("child-release-target", fixture.Events);
        Assert.True(fixture.Events.IndexOf("child-release") < fixture.Events.IndexOf("release"));
        Assert.Contains(fixture.Target.DataRoot.CanonicalPath, failure.Receipt.Migration.KnownOwnedPaths);
    }

    [Fact]
    public async Task A_changed_final_child_review_cannot_be_implicitly_merged_into_publication()
    {
        var fixture = new Fixture { EnableChild = true, HasTarget = false, StaleAfterFinalReview = true };
        await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, fixture.Reviews.Count);
        Assert.DoesNotContain("child-publish", fixture.Events);
        Assert.DoesNotContain("writer", fixture.Events);
    }

    [Fact]
    public async Task Child_final_observation_cannot_replace_the_verified_source_snapshot_identity()
    {
        var fixture = new Fixture { EnableChild = true, HasTarget = false, WrongChildFinalSource = true };
        await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Single(fixture.Reviews);
        Assert.DoesNotContain("child-create-review", fixture.Events);
        Assert.DoesNotContain("child-publish", fixture.Events);
    }

    [Fact]
    public async Task Child_publication_acknowledgement_cancellation_keeps_observed_new_and_never_reopens_old()
    {
        var primary = new OperationCanceledException("supplied child publication acknowledgement");
        var fixture = new Fixture { EnableChild = true, HasTarget = false, AfterResumeFailure = primary };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Equal(ManagedSpaceMigrationRecoveryErrorCode.Failed, failure.Code);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.New, failure.Receipt.Migration.Ownership);
        Assert.True(failure.Receipt.Migration.OwnershipTransferred);
        Assert.DoesNotContain("resume-old-source", fixture.Events);
        Assert.DoesNotContain("writer", fixture.Events);
    }

    [Fact]
    public async Task Child_cleanup_cancellation_does_not_replace_the_copy_primary()
    {
        var closing = new OperationCanceledException("supplied child close");
        var fixture = new Fixture { EnableChild = true, HasTarget = false, FailureAt = "child-copy", ChildCloseFailure = closing };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(fixture.Failure, failure.PrimaryFailure);
        Assert.Contains(closing, failure.CleanupFailures);
        Assert.Equal(ManagedSpaceMigrationRecoveryErrorCode.Failed, failure.Code);
    }

    [Fact]
    public async Task An_unobserved_child_publication_never_reuses_the_previous_old_owner_receipt()
    {
        var fixture = new Fixture { EnableChild = true, HasTarget = false,
            AfterResumeFailure = new IOException("supplied publication acknowledgement"), ThrowReceiptAfterResume = true };
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(fixture.AfterResumeFailure, failure.PrimaryFailure);
        Assert.Equal(ManagedSpaceMaintenanceOwnership.Unknown, failure.Receipt.Migration.Ownership);
        Assert.Null(failure.Receipt.Migration.OwnershipTransferred);
        Assert.DoesNotContain("resume-old-source", fixture.Events);
        Assert.DoesNotContain("writer", fixture.Events);
    }

    [Theory]
    [InlineData(ManagedSpaceMaintenanceOwnership.Old, false)]
    [InlineData(ManagedSpaceMaintenanceOwnership.New, false)]
    [InlineData(ManagedSpaceMaintenanceOwnership.Old, true)]
    [InlineData(ManagedSpaceMaintenanceOwnership.New, true)]
    public async Task Ready_observer_failure_preserves_exact_owner_or_unknown_without_closing_an_adopted_host(
        ManagedSpaceMaintenanceOwnership ownership, bool differentLeaseInstance)
    {
        var fixture = new Fixture { Ownership = ownership,
            Decision = ownership == ManagedSpaceMaintenanceOwnership.Old
                ? ManagedSpaceMigrationRecoveryDecision.ReopenSource : ManagedSpaceMigrationRecoveryDecision.ResumeTarget,
            FailureAt = ownership == ManagedSpaceMaintenanceOwnership.Old ? "activate-source" : "activate-target" };
        IRootClaimLease actual = ownership == ManagedSpaceMaintenanceOwnership.Old ? fixture.SourceWriter : fixture.TargetWriter;
        var primary = new OperationCanceledException("supplied recovered Ready observer failure");
        var cleanup = new IOException("supplied recovered observer cleanup");
        var ready = new ManagedSpaceMigrationHostReadyException(
            differentLeaseInstance ? new Lease(actual.Context) : actual, primary, [cleanup]);
        fixture.Failure = ready;
        ManagedSpaceMigrationRecoveryException failure = await fixture.FailsAsync(TestContext.Current.CancellationToken);
        Assert.Same(primary, failure.PrimaryFailure);
        Assert.Same(ready, failure.HostReadyFailure);
        Assert.Contains(cleanup, failure.CleanupFailures);
        Assert.Equal(ManagedSpaceMigrationRecoveryErrorCode.Failed, failure.Code);
        Assert.Equal<bool?>(differentLeaseInstance ? null : true,
            ownership == ManagedSpaceMaintenanceOwnership.Old ? failure.Receipt.SourceActivated : failure.Receipt.Migration.TargetActivated);
        Assert.Null(failure.Receipt.RecoveryReleased);
        Assert.DoesNotContain("close-host", fixture.Events);
        Assert.DoesNotContain("confirm-unactivated", fixture.Events);
        Assert.DoesNotContain("confirm", fixture.Events);
        Assert.DoesNotContain("complete", fixture.Events);
    }

    private sealed class Fixture : IManagedSpaceRelocationRecoveryCatalog, IManagedSpaceRelocationRecoveryFactory,
        IManagedSpaceMigrationRecoveryHost, IUserDataRelocationRecoveryDatabaseVerifier,
        IUserDataRelocationDatabaseSnapshotter, IUserDataRelocationDatabaseRebinder, IAudioRelocationTargetBinder
    {
        public static readonly string SourceHash = new('A', 64), TargetHash = new('B', 64), InventoryHash = new('C', 64),
            DescriptorHash = new('D', 64), RegistryHash = new('E', 64), ChildReboundHash = new('F', 64), ChildFinalHash = new('9', 64);
        public readonly Guid MigrationId = Guid.NewGuid(), MaintenanceEpoch = Guid.NewGuid(), RecoveryEpoch = Guid.NewGuid();
        public readonly SpaceId SpaceId = new(Guid.NewGuid());
        public readonly SpaceContext Source, Target;
        public readonly Lease SourceWriter, TargetWriter;
        public readonly Cap Recovery;
        public readonly Child Continuation;
        public Data VerificationData;
        public Use VerificationUse;
        public readonly List<string> Events = [];
        public readonly List<CancellationToken> FinalTokens = [];
        public readonly List<long?> VerifiedSourceLengths = [];
        public readonly List<IReadOnlyList<string>> VerifiedMigrations = [];
        public readonly List<ManagedSpaceMigrationRecoveryReview> Reviews = [];
        public readonly IReadOnlySet<string> CopiedOriginals = new HashSet<string>(StringComparer.Ordinal) { "library\u001fbook/page.png" };
        public ManagedSpaceMaintenanceOwnership Ownership = ManagedSpaceMaintenanceOwnership.Old;
        public ManagedSpaceMigrationRecoveryDecision Decision = ManagedSpaceMigrationRecoveryDecision.ResumeTarget;
        public ManagedSpaceMigrationRecoveryDecision? FinalDecision;
        public ManagedSpaceRelocationCheckpoint? InitialCheckpoint;
        public bool HasTarget = true, SourceAborted, WrongSelectedEpoch, WrongDatabaseEvidence, StaleAfterReview, UnknownPublication;
        public bool ChangeDatabaseAfterResume, WrongEvidenceAfterResume, Resumed;
        public bool EnableChild, PreparedChild, ReviewedChild, StaleAfterFinalReview, WrongChildFinalSource, ThrowReceiptAfterResume, WrongOwnerWriter;
        public bool? SourceClosed = true;
        public string? FailureAt;
        public Exception Failure = new IOException("supplied recovery failure");
        public Exception? DataGetterFailure, AfterResumeFailure, CloseFailure, HostCloseFailure, ChildCloseFailure;
        public bool UnconfirmedHostClosed;
        public Action<string>? OnStep;
        public long Generation = 5;

        public Fixture()
        {
            Source = new(new SpaceDescriptor(SpaceId, "fixture"), new RootIdentitySnapshot(new(17, new string('1', 32)), @"T:\not-created-recovery-source", [], false), DescriptorHash);
            Target = new(new SpaceDescriptor(SpaceId, "fixture"), new RootIdentitySnapshot(new(18, new string('2', 32)), @"T:\not-created-recovery-target", [], false), DescriptorHash);
            SourceWriter = new(Source); TargetWriter = new(Target);
            Recovery = new(this); Continuation = new(this); VerificationData = new(this); VerificationUse = new(this);
        }
        public ManagedSpaceMigrationRecoveryService Service() => new(this, this, this, this,
            EnableChild ? this : null, EnableChild ? this : null, EnableChild ? this : null);
        public ManagedSpaceRecoverySelector Selector() => new(MigrationId, MaintenanceEpoch, RegistryHash);
        public Task<ManagedSpaceMigrationRecoveryResult> RunAsync(CancellationToken token) => Service().RecoverAsync(
            new(MigrationId, MaintenanceEpoch, RegistryHash), ReviewAsync, token);
        public Task<ManagedSpaceMigrationRecoveryException> FailsAsync(CancellationToken token) =>
            Assert.ThrowsAsync<ManagedSpaceMigrationRecoveryException>(() => RunAsync(token));
        public void Step(string name) { Events.Add(name); OnStep?.Invoke(name); if (FailureAt == name) throw Failure; }
        private Task<ManagedSpaceMigrationRecoveryDecision> ReviewAsync(ManagedSpaceMigrationRecoveryReview view, CancellationToken token)
        {
            Reviews.Add(view); Step("review"); return Task.FromResult(Reviews.Count > 1 ? FinalDecision ?? Decision : Decision);
        }
        public void EnsureRecoveryLifetimeActive() { }
        public Task ActivateRecoveredSourceAsync(IRootClaimLease lease, CancellationToken token)
        {
            FinalTokens.Add(token); Assert.Same(SourceWriter, lease); Step("activate-source"); return Task.CompletedTask;
        }
        public Task ActivateRecoveredTargetAsync(IRootClaimLease lease, CancellationToken token)
        {
            FinalTokens.Add(token); Assert.Same(TargetWriter, lease); Step("activate-target"); return Task.CompletedTask;
        }
        public Task CloseUnconfirmedRecoveredHostAsync(ManagedSpaceMaintenanceOwnership ownership, CancellationToken token)
        {
            Step("close-host"); if (HostCloseFailure is not null) throw HostCloseFailure;
            UnconfirmedHostClosed = true; return Task.CompletedTask;
        }
        public ValueTask<IReadOnlyList<ManagedSpaceRelocationRecoverySummary>> ListAsync(CancellationToken token)
        {
            Step("list");
            return ValueTask.FromResult<IReadOnlyList<ManagedSpaceRelocationRecoverySummary>>([new(MigrationId, MaintenanceEpoch,
                SpaceId, Ownership, ManagedSpaceRelocationCheckpoint.Reviewed, Generation, RegistryHash, Source,
                HasTarget ? Target : null, SourceClosed, false, [])]);
        }
        public IManagedSpaceRelocationRecovery Create(ManagedSpaceRecoverySelector selector)
        {
            Step("factory"); Assert.Equal(MigrationId, selector.MigrationId); return Recovery;
        }
        public ManagedSpaceRelocationRecoveryFacts Facts()
        {
            ManagedSpaceRelocationCheckpoint checkpoint = SourceAborted ? ManagedSpaceRelocationCheckpoint.Aborted : Ownership == ManagedSpaceMaintenanceOwnership.New
                ? ManagedSpaceRelocationCheckpoint.OwnershipTransferred : ReviewedChild ? ManagedSpaceRelocationCheckpoint.Reviewed
                : PreparedChild ? ManagedSpaceRelocationCheckpoint.SnapshotFixed
                : InitialCheckpoint ?? (HasTarget ? ManagedSpaceRelocationCheckpoint.Reviewed : ManagedSpaceRelocationCheckpoint.SourceDrained);
            var empty = new ManagedSpaceRelocationRecoveryFacts(MigrationId, WrongSelectedEpoch ? Guid.NewGuid() : MaintenanceEpoch,
                RecoveryEpoch, SpaceId, Ownership, checkpoint, Generation, RegistryHash, Source, HasTarget ? Target : null,
                null, null, null, null, null, [], SourceClosed, true, false, null, []);
            string targetHash = ChangeDatabaseAfterResume && Resumed ? SourceHash : ReviewedChild ? ChildFinalHash : TargetHash;
            bool sourceRequired = empty.RequiresOwnedSourceSnapshot, targetRequired = empty.RequiresOwnedTargetDatabase;
            ManagedSpaceOwnershipTransferFacts? transfer = !targetRequired ? null : new(MigrationId, SpaceId, Source.DataRoot, Target.DataRoot,
                DescriptorHash, DescriptorHash, Generation, RegistryHash, InventoryHash, 4096, SourceHash,
                ReviewedChild ? 12288 : 4096, targetHash, ["migration-1"], MaintenanceEpoch);
            return empty with { InventorySha256 = sourceRequired ? InventoryHash : null,
                SourceDatabaseLength = sourceRequired ? 4096 : null, SourceDatabaseSha256 = sourceRequired ? SourceHash : null,
                TargetDatabaseLength = targetRequired ? ReviewedChild ? 12288 : 4096 : null, TargetDatabaseSha256 = targetRequired ? targetHash : null,
                AppliedMigrations = sourceRequired || targetRequired ? new[] { "migration-1" } : Array.Empty<string>(), TransferFacts = transfer };
        }
        public Task<UserDataRelocationRecoveryDatabaseEvidence> VerifyAsync(IManagedSpaceRecoveryUse use,
            IManagedSpaceRelocationRecoveryData data, ManagedSpaceRelocationRecoveryFacts expected, CancellationToken token)
        {
            Assert.Same(VerificationData, data); Assert.Same(VerificationUse, use); use.EnsureActive(); Step("verify");
            VerifiedSourceLengths.Add(expected.SourceDatabaseLength); VerifiedMigrations.Add(expected.AppliedMigrations);
            return Task.FromResult(new UserDataRelocationRecoveryDatabaseEvidence(expected.SourceDatabaseLength,
                WrongDatabaseEvidence || WrongEvidenceAfterResume && Resumed ? TargetHash : expected.SourceDatabaseSha256,
                expected.TargetDatabaseLength, expected.TargetDatabaseSha256, expected.AppliedMigrations));
        }
        public Task<UserDataRelocationRecoverySourceSnapshotEvidence> VerifySourceSnapshotAsync(IManagedSpaceRecoveryUse use,
            IManagedSpaceRelocationRecoveryData data, long expectedLength, string expectedSha256, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.Same(VerificationData, data); Assert.Same(VerificationUse, use); use.EnsureActive();
            Assert.Equal(4096, expectedLength); Assert.Equal(SourceHash, expectedSha256); Step("verify-source-snapshot");
            // Supplied fixture evidence only; no database or physical ownership proof.
            return Task.FromResult(new UserDataRelocationRecoverySourceSnapshotEvidence(4096,
                WrongDatabaseEvidence || WrongEvidenceAfterResume && Resumed ? TargetHash : SourceHash, ["migration-1"]));
        }
        public Task<UserDataRelocationRecoveryTargetResetEvidence> ResetTargetFromOwnedSourceSnapshotAsync(IManagedSpaceRecoveryUse use,
            IManagedSpaceRelocationRecoveryData data, ManagedSpaceRelocationRecoveryFacts expected, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.Same(VerificationData, data); Assert.Same(VerificationUse, use); use.EnsureActive();
            Assert.Equal(MigrationId, expected.MigrationId); Assert.Equal(RecoveryEpoch, expected.RecoveryEpoch); Step("reset-target");
            // The App consumer never rebuilds a database; this fake must not report a real reset.
            return Task.FromException<UserDataRelocationRecoveryTargetResetEvidence>(
                new InvalidOperationException("Unexpected recovery database reset in the App-only fixture."));
        }
        public Task<UserDataRelocationRecoverySourceSnapshotEvidence> CaptureSourceSnapshotAsync(IManagedSpaceRecoveryUse use,
            IManagedSpaceRelocationRecoveryData data, CancellationToken token)
        {
            Assert.Same(VerificationData, data); Assert.Same(VerificationUse, use); use.EnsureActive(); Step("capture-source");
            return Task.FromResult(new UserDataRelocationRecoverySourceSnapshotEvidence(4096, SourceHash, ["migration-1"]));
        }
        public Task<ManagedSpaceRelocationDatabaseFacts> CaptureAsync(IManagedSpaceMaintenanceUse use,
            IManagedSpaceRelocationTarget target, CancellationToken token)
        {
            Step("capture-target");
            return Task.FromException<ManagedSpaceRelocationDatabaseFacts>(new InvalidOperationException("Never recapture a prepared recovery database."));
        }
        public Task ValidateAsync(IManagedSpaceMaintenanceUse use, IManagedSpaceRelocationTarget target,
            UserDataRelocationDatabaseRebindRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); use.EnsureActive(); Assert.Same(Continuation.Target, target);
            Assert.Empty(request.AvailableOriginalIdentities); Step("child-validate"); return Task.CompletedTask;
        }
        public Task<UserDataRelocationDatabaseRebindResult> RebindAsync(IManagedSpaceMaintenanceUse use,
            IManagedSpaceRelocationTarget target, UserDataRelocationDatabaseRebindRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); use.EnsureActive(); Assert.Same(Continuation.Target, target);
            Assert.Same(CopiedOriginals, request.AvailableOriginalIdentities); Step("child-rebind");
            return Task.FromResult(new UserDataRelocationDatabaseRebindResult(0, 0, 0, 0, 0, 0, 0, 8192, ChildReboundHash, ["migration-1"]));
        }
        public Task<AudioRelocationTargetBindingResult> RebindIfPresentAsync(IManagedSpaceMaintenanceUse use,
            IManagedSpaceRelocationTarget target, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); use.EnsureActive(); Assert.Same(Continuation.Target, target); Step("child-audio");
            return Task.FromResult(new AudioRelocationTargetBindingResult(AudioRelocationTargetBindingState.Rebound, 1, 2, 0));
        }
        public Task<ManagedSpaceRelocationDatabaseFacts> ObserveFinalAsync(IManagedSpaceMaintenanceUse use,
            IManagedSpaceRelocationTarget target, ManagedSpaceRelocationDatabaseFacts sourceSnapshot, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); use.EnsureActive(); Assert.Same(Continuation.Target, target); Step("child-final");
            Assert.Equal(4096, sourceSnapshot.SourceDatabaseLength); Assert.Equal(SourceHash, sourceSnapshot.SourceDatabaseSha256);
            Assert.Equal(8192, sourceSnapshot.TargetDatabaseLength); Assert.Equal(ChildReboundHash, sourceSnapshot.TargetDatabaseSha256);
            return Task.FromResult(new ManagedSpaceRelocationDatabaseFacts(4096, WrongChildFinalSource ? TargetHash : SourceHash,
                12288, ChildFinalHash, ["migration-1"]));
        }
    }

    private sealed class Cap(Fixture fixture) : IManagedSpaceRelocationRecovery
    {
        public bool Activated, Completed;
        public bool? Released;
        public ValueTask<ManagedSpaceRelocationRecoveryFacts> BeginAsync(CancellationToken token)
        { fixture.Step("begin"); return ValueTask.FromResult(fixture.Facts()); }
        public ValueTask<ManagedSpaceRelocationRecoveryFacts> RevalidateAsync(CancellationToken token)
        { fixture.Step("revalidate"); return ValueTask.FromResult(fixture.Facts()); }
        public ValueTask<IManagedSpaceRelocationRecoveryData> CreateDatabaseVerificationAccessAsync(ManagedSpaceRelocationRecoveryFacts expected, CancellationToken token)
        { fixture.Step("data"); fixture.VerificationData = new Data(fixture); return ValueTask.FromResult<IManagedSpaceRelocationRecoveryData>(fixture.VerificationData); }
        public ValueTask<ManagedSpaceRelocationRecoveryFacts> ReobserveOwnershipAsync(ManagedSpaceRelocationRecoveryFacts expected, CancellationToken token)
        {
            fixture.Step("reobserve");
            if (fixture.StaleAfterReview || fixture.StaleAfterFinalReview && fixture.Reviews.Count > 1) fixture.Generation++;
            return ValueTask.FromResult(fixture.Facts());
        }
        public ValueTask<IManagedSpaceRelocationMaintenance> ResumeMigrationAsync(ManagedSpaceRelocationRecoveryFacts expected, CancellationToken token)
        {
            Assert.True(fixture.EnableChild); fixture.Step("child-prepare");
            fixture.HasTarget = true; fixture.PreparedChild = true;
            return ValueTask.FromResult<IManagedSpaceRelocationMaintenance>(fixture.Continuation);
        }
        public ValueTask<ManagedSpaceOwnershipTransferReceipt> ResumeOldAsync(ManagedSpaceRelocationRecoveryFacts expected,
            ManagedSpaceRecoveryOldAction action, CancellationToken token)
        {
            fixture.Step(action == ManagedSpaceRecoveryOldAction.ReopenSource ? "resume-old-source" : "resume-old-target");
            fixture.Ownership = fixture.UnknownPublication ? ManagedSpaceMaintenanceOwnership.Unknown
                : action == ManagedSpaceRecoveryOldAction.ReopenSource ? ManagedSpaceMaintenanceOwnership.Old : ManagedSpaceMaintenanceOwnership.New;
            fixture.SourceAborted = action == ManagedSpaceRecoveryOldAction.ReopenSource && !fixture.UnknownPublication;
            fixture.Resumed = true;
            fixture.Generation++;
            if (fixture.AfterResumeFailure is not null) throw fixture.AfterResumeFailure;
            return ValueTask.FromResult(new ManagedSpaceOwnershipTransferReceipt(fixture.Ownership, fixture.Generation,
                Fixture.RegistryHash, [fixture.Source.DataRoot.CanonicalPath]));
        }
        public ValueTask<ManagedSpaceOwnershipTransferReceipt> ResumeNewAsync(ManagedSpaceRelocationRecoveryFacts expected, CancellationToken token)
        {
            fixture.Step("resume-new"); fixture.Generation++;
            return ValueTask.FromResult(new ManagedSpaceOwnershipTransferReceipt(ManagedSpaceMaintenanceOwnership.New,
                fixture.Generation, Fixture.RegistryHash, [fixture.Target.DataRoot.CanonicalPath]));
        }
        public ValueTask<IRootClaimLease> CreateCurrentOwnerWriterLeaseAsync(ManagedSpaceRelocationRecoveryFacts expected, CancellationToken token)
        {
            fixture.FinalTokens.Add(token); fixture.Step("writer");
            if (fixture.PreparedChild) { Assert.True(fixture.Continuation.Closed); Assert.False(fixture.Continuation.Target.Active); }
            bool source = fixture.Ownership == ManagedSpaceMaintenanceOwnership.Old;
            if (fixture.WrongOwnerWriter) source = !source;
            return ValueTask.FromResult<IRootClaimLease>(source ? fixture.SourceWriter : fixture.TargetWriter);
        }
        public ValueTask ConfirmActivatedAsync(IRootClaimLease lease, CancellationToken token)
        { fixture.FinalTokens.Add(token); fixture.Step("confirm"); Activated = true; return ValueTask.CompletedTask; }
        public ValueTask ConfirmUnactivatedHostClosedAsync(IRootClaimLease lease, CancellationToken token)
        {
            fixture.Step("confirm-unactivated");
            Assert.Same(fixture.Ownership == ManagedSpaceMaintenanceOwnership.Old ? fixture.SourceWriter : fixture.TargetWriter, lease);
            Assert.True(fixture.UnconfirmedHostClosed); return ValueTask.CompletedTask;
        }
        public ValueTask CompleteAsync(CancellationToken token)
        { fixture.FinalTokens.Add(token); fixture.Step("complete"); Completed = true; return ValueTask.CompletedTask; }
        public ManagedSpaceRecoveryReceipt ReadReceipt()
        {
            if (fixture.ThrowReceiptAfterResume && fixture.Resumed) throw new IOException("supplied receipt observation failure");
            return new(fixture.MigrationId, fixture.MaintenanceEpoch, fixture.RecoveryEpoch,
                fixture.MigrationId, fixture.Ownership, fixture.Facts().Checkpoint, true, fixture.SourceClosed,
                Activated && fixture.Ownership == ManagedSpaceMaintenanceOwnership.Old,
                Activated && fixture.Ownership == ManagedSpaceMaintenanceOwnership.New, Released, Completed,
                false, [fixture.Source.DataRoot.CanonicalPath], []);
        }
        public ValueTask DisposeAsync()
        {
            fixture.Step("release");
            if (fixture.CloseFailure is not null) throw fixture.CloseFailure;
            Released = Completed ? true : null; return ValueTask.CompletedTask;
        }
    }

    private sealed class Child : IManagedSpaceRelocationMaintenance
    {
        private readonly Fixture _fixture;
        private ManagedSpaceOwnershipTransferFacts? _review;
        public Child(Fixture fixture) { _fixture = fixture; Target = new(fixture); }
        public ChildTarget Target { get; }
        public bool Closed { get; private set; }
        public Guid MigrationId => _fixture.MigrationId;
        public SpaceContext SourceContext => _fixture.Source;
        public ManagedSpaceMaintenancePurpose Purpose => ManagedSpaceMaintenancePurpose.Relocate;
        public long ExpectedRegistryGeneration => _fixture.Generation;
        public string ExpectedRegistryRawSha256 => Fixture.RegistryHash;
        public ValueTask BeginAsync(CancellationToken token)
        { _fixture.Step("child-begin"); return Unexpected(); }
        public ValueTask HandoffDrainedSourceAsync(CancellationToken token) => Unexpected();
        public ValueTask ConfirmSourceHostClosedAsync(IRootClaimLease exactSource, CancellationToken token) => Unexpected();
        public ValueTask<IManagedSpaceRelocationTarget> CreateTargetAsync(CancellationToken token)
        { _fixture.Step("child-target"); return ValueTask.FromResult<IManagedSpaceRelocationTarget>(Target); }
        public ValueTask<ManagedSpaceRelocationCopyResult> CopyAndVerifyFilesAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Assert.True(Target.Active); _fixture.Step("child-copy");
            return ValueTask.FromResult(new ManagedSpaceRelocationCopyResult(Fixture.InventoryHash, 1, 17,
                [_fixture.Target.DataRoot.CanonicalPath], _fixture.CopiedOriginals));
        }
        public ValueTask<ManagedSpaceOwnershipTransferFacts> CreateReviewAsync(ManagedSpaceRelocationDatabaseFacts databaseFacts,
            CancellationToken token)
        {
            Assert.False(Target.Active); Assert.True(Target.Closed); _fixture.Step("child-create-review");
            Assert.Equal(12288, databaseFacts.TargetDatabaseLength); Assert.Equal(Fixture.ChildFinalHash, databaseFacts.TargetDatabaseSha256);
            _fixture.ReviewedChild = true; _fixture.Generation++;
            _review = _fixture.Facts().TransferFacts!;
            return ValueTask.FromResult<ManagedSpaceOwnershipTransferFacts>(_review);
        }
        public ValueTask<ManagedSpaceOwnershipTransferReceipt> PublishOwnershipAsync(ManagedSpaceOwnershipTransferFacts facts,
            CancellationToken token)
        {
            Assert.Same(_review, facts); Assert.True(Target.Closed); _fixture.Step("child-publish");
            _fixture.Ownership = ManagedSpaceMaintenanceOwnership.New; _fixture.Resumed = true; _fixture.Generation++;
            if (_fixture.AfterResumeFailure is not null) throw _fixture.AfterResumeFailure;
            return ValueTask.FromResult(new ManagedSpaceOwnershipTransferReceipt(ManagedSpaceMaintenanceOwnership.New,
                _fixture.Generation, Fixture.RegistryHash, [_fixture.Source.DataRoot.CanonicalPath, _fixture.Target.DataRoot.CanonicalPath]));
        }
        public ValueTask<IRootClaimLease> CreateTargetWriterLeaseAsync(CancellationToken token) =>
            ValueTask.FromException<IRootClaimLease>(new InvalidOperationException("The parent alone mints the current writer."));
        public ValueTask ConfirmUnactivatedTargetHostClosedAsync(IRootClaimLease exactTarget, CancellationToken token) => Unexpected();
        public ValueTask ConfirmActivatedAsync(IRootClaimLease actualTargetLease, CancellationToken token) => Unexpected();
        public ValueTask CompleteAsync(CancellationToken token) => Unexpected();
        public ManagedSpaceMaintenanceReceipt ReadReceipt()
        {
            if (_fixture.ThrowReceiptAfterResume && _fixture.Resumed) throw new IOException("supplied child receipt observation failure");
            return new(_fixture.MigrationId, _fixture.Ownership, _fixture.Source,
                _fixture.Target, null, null, Target.Closed && !Target.Active, null, null, null,
                [_fixture.Source.DataRoot.CanonicalPath, _fixture.Target.DataRoot.CanonicalPath], _fixture.SourceClosed);
        }
        public async ValueTask DisposeAsync()
        {
            await Target.DisposeAsync(); _fixture.Step("child-release");
            if (_fixture.ChildCloseFailure is not null) throw _fixture.ChildCloseFailure;
            Closed = true;
        }
        private static ValueTask Unexpected() => ValueTask.FromException(new InvalidOperationException("Unexpected second maintenance lifecycle."));
    }

    private sealed class ChildTarget(Fixture fixture) : IManagedSpaceRelocationTarget
    {
        public bool Active { get; private set; }
        public bool Closed { get; private set; }
        public Guid MigrationId => fixture.MigrationId;
        public SpaceId SpaceId => fixture.SpaceId;
        public SpaceContext SourceContext => fixture.Source;
        public SpaceContext TargetContext => fixture.Target;
        public string SourceDatabasePath => "not-opened-source-main";
        public string OwnedStagedDatabasePath => "not-opened-already-prepared-target";
        public IManagedSpaceMaintenanceUse RetainUse()
        {
            Assert.False(Active); Assert.False(Closed); fixture.Step("child-retain"); Active = true;
            return new ChildUse(this, fixture);
        }
        public ValueTask DisposeAsync()
        {
            Assert.False(Active);
            if (!Closed) { fixture.Step("child-release-target"); Closed = true; }
            return ValueTask.CompletedTask;
        }
        private sealed class ChildUse(ChildTarget target, Fixture fixture) : IManagedSpaceMaintenanceUse
        {
            public Guid MigrationId => fixture.MigrationId;
            public void EnsureActive() => Assert.True(target.Active && !target.Closed);
            public ValueTask DisposeAsync()
            { fixture.Step("child-release-use"); target.Active = false; return ValueTask.CompletedTask; }
        }
    }

    private sealed class Data(Fixture fixture) : IManagedSpaceRelocationRecoveryData
    {
        public Guid MigrationId => fixture.MigrationId;
        public Guid RecoveryEpoch => fixture.RecoveryEpoch;
        public ManagedSpaceMaintenanceOwnership Ownership => fixture.Ownership;
        public ManagedSpaceRelocationCheckpoint Checkpoint => fixture.Facts().Checkpoint;
        public SpaceContext SourceContext => fixture.DataGetterFailure is null ? fixture.Source : throw fixture.DataGetterFailure;
        public SpaceContext? TargetContext => fixture.HasTarget ? fixture.Target : null;
        public string SourceMainDatabasePath => "not-opened-private-source-main";
        public bool SourceHostClosed => fixture.SourceClosed == true;
        public string? OwnedSourceSnapshotPath => fixture.Facts().RequiresOwnedSourceSnapshot ? "not-opened-source-snapshot" : null;
        public string? OwnedTargetDatabasePath => fixture.Facts().RequiresOwnedTargetDatabase ? "not-opened-target-db" : null;
        public IManagedSpaceRecoveryUse RetainUse() { fixture.Step("retain"); fixture.VerificationUse = new Use(fixture); return fixture.VerificationUse; }
        public ValueTask DisposeAsync() { fixture.Step("release-data"); return ValueTask.CompletedTask; }
    }

    private sealed class Use(Fixture fixture) : IManagedSpaceRecoveryUse
    {
        private bool _released;
        public Guid MigrationId => fixture.MigrationId;
        public Guid RecoveryEpoch => fixture.RecoveryEpoch;
        public void EnsureActive() { if (_released) throw new ObjectDisposedException("fake recovery use"); }
        public ValueTask DisposeAsync() { fixture.Step("release-use"); _released = true; return ValueTask.CompletedTask; }
    }

    private sealed class Lease : IRootClaimLease
    {
        public Lease(SpaceContext context) { Context = context; Reference = new(Guid.NewGuid(), Guid.NewGuid(), context.SpaceId, context.DataRoot.Identity); }
        public SpaceContext Context { get; }
        public RootClaimLeaseReference Reference { get; }
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
