using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Lifecycle;

public sealed class DesktopLifecycleOutcomeTests
{
    [Fact]
    public void Primary_and_cleanup_failures_keep_stable_process_facts()
    {
        var outcome = new DesktopLifecycleOutcome();
        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyAdmission,
            new SpaceClaimException("writer.registry_corrupt"),
            "desktop.legacy_admission_failed");
        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyDrain,
            new IOException("drain failed"),
            "desktop.legacy_drain_failed",
            cleanup: true);
        outcome.MarkTerminal();

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Equal(1, snapshot.ExitCode);
        Assert.True(snapshot.IsTerminal);
        Assert.Equal(
            "writer.registry_corrupt",
            snapshot.Primary?.Code);
        Assert.Equal(
            DesktopLifecyclePhases.LegacyAdmission,
            snapshot.Primary?.Phase);
        Assert.Equal(
            "desktop.legacy_drain_failed",
            snapshot.CleanupFailure?.Code);
        Assert.True(snapshot.CleanupFailure!.Cleanup);
        Assert.Equal(2, snapshot.Failures.Count);
    }

    [Fact]
    public void Diagnostic_format_has_no_exception_message_or_path_dependency()
    {
        var outcome = new DesktopLifecycleOutcome();
        outcome.RecordFailure(
            DesktopLifecyclePhases.Preferences,
            new UnauthorizedAccessException(@"Denied: C:\private\profile"),
            "desktop.preferences_failed");
        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyRelease,
            "desktop.legacy_release_failed",
            exceptionType: "System.IO.IOException",
            cleanup: true);
        outcome.MarkTerminal();

        string text = DesktopLifecycleDiagnostics.Format(outcome.Capture());

        Assert.Contains("primary=preferences:desktop.preferences_failed", text);
        Assert.Contains("cleanup=legacy-release:desktop.legacy_release_failed", text);
        Assert.Contains("System.UnauthorizedAccessException", text);
        Assert.DoesNotContain(@"C:\private\profile", text);
        Assert.DoesNotContain("Denied:", text);
    }

    [Fact]
    public void Terminal_outcome_without_failures_is_success()
    {
        var outcome = new DesktopLifecycleOutcome();
        outcome.MarkTerminal();

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Equal(0, snapshot.ExitCode);
        Assert.True(snapshot.IsTerminal);
        Assert.False(snapshot.RequiresUserNotice);
        Assert.Empty(snapshot.Failures);
    }

    [Fact]
    public void Known_w1_contract_code_is_preserved_without_message_parsing()
    {
        var outcome = new DesktopLifecycleOutcome();
        outcome.RecordFailure(
            DesktopLifecyclePhases.AppStart,
            new DesktopLaunchContractException(
                "w1.launch_paths_mismatch"),
            "desktop.app_start_failed");

        DesktopLifecycleFailure failure =
            Assert.Single(outcome.Capture().Failures);

        Assert.Equal("w1.launch_paths_mismatch", failure.Code);
        Assert.True(failure.AttributionKnown);
    }

    [Fact]
    public void Presenter_uses_process_channels_without_target_root_access()
    {
        var outcome = new DesktopLifecycleOutcome();
        outcome.RecordFailure(
            DesktopLifecyclePhases.Shutdown,
            "desktop.shutdown_incomplete",
            cleanup: true);
        outcome.MarkTerminal();
        string? standardError = null;
        string? userNotice = null;

        DesktopLifecycleDiagnostics.Present(
            outcome.Capture(),
            message => standardError = message,
            message => userNotice = message);

        Assert.Equal(standardError, userNotice);
        Assert.Contains(
            "cleanup=shutdown:desktop.shutdown_incomplete",
            standardError!);
    }

    [Fact]
    public void Structured_mixed_failure_preserves_primary_cleanup_and_boundary()
    {
        var outcome = new DesktopLifecycleOutcome();
        var primary = new SpaceClaimException("space.root_conflict");
        var cleanup =
            new IOException(@"cleanup failed at C:\private\staging");
        var facts = new SpacesFailureFacts(
            primary,
            [cleanup],
            SpacesFailurePhase.StartupAdmission,
            "writer.startup_failed",
            "space.root_conflict");
        var spacesFailure = new SpacesFailureAggregateException(facts);

        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyAdmission,
            spacesFailure,
            "desktop.legacy_admission_failed");

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Equal(
            "space.root_conflict",
            DesktopLifecycleExceptionCodes.For(
                spacesFailure,
                "desktop.legacy_admission_failed"));
        Assert.Equal(
            "space.root_conflict",
            snapshot.Primary?.Code);
        Assert.Equal(
            "spaces.startup-admission",
            snapshot.Primary?.Phase);
        Assert.Same(
            primary,
            facts.PrimaryFailure);
        Assert.Equal(
            "desktop.lifecycle_cleanup_failed",
            snapshot.CleanupFailure?.Code);
        Assert.Contains(snapshot.Failures, item =>
            item.Code == "writer.startup_failed"
            && !item.AttributionKnown);
        string text = DesktopLifecycleDiagnostics.Format(snapshot);
        Assert.Contains(
            "primary=spaces.startup-admission:space.root_conflict",
            text);
        Assert.Contains(
            "cleanup=spaces.startup-admission:desktop.lifecycle_cleanup_failed",
            text);
        Assert.DoesNotContain(@"C:\private\staging", text);
    }

    [Fact]
    public void Opaque_aggregate_is_not_flattened_or_inner_first()
    {
        var outcome = new DesktopLifecycleOutcome();
        var opaque = new AggregateException(
            new SpaceClaimException("must.not.infer"),
            new IOException("opaque cleanup"));

        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyAdmission,
            opaque,
            "desktop.legacy_admission_failed");

        DesktopLifecycleFailure failure =
            Assert.Single(outcome.Capture().Failures);
        Assert.Equal(
            "desktop.legacy_admission_failed",
            DesktopLifecycleExceptionCodes.For(
                opaque,
                "desktop.legacy_admission_failed"));
        Assert.Equal("desktop.legacy_admission_failed", failure.Code);
        Assert.Equal("System.AggregateException", failure.ExceptionType);
        Assert.False(failure.AttributionKnown);
        Assert.DoesNotContain("must.not.infer", failure.Code);
    }

    [Fact]
    public void Only_cleanup_keeps_boundary_unknown_and_cleanup_known()
    {
        var outcome = new DesktopLifecycleOutcome();
        var cleanup = new SpaceClaimException("writer.release_root_changed");
        var facts = new SpacesFailureFacts(
            null,
            [cleanup],
            SpacesFailurePhase.SessionRelease,
            "writer.release_failed");
        var failure = new SpacesFailureAggregateException(facts);

        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyRelease,
            failure,
            "desktop.legacy_release_failed");

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Null(snapshot.Primary);
        Assert.Equal(
            "writer.release_root_changed",
            snapshot.CleanupFailure?.Code);
        Assert.Equal(
            "spaces.session-release",
            snapshot.CleanupFailure?.Phase);
        Assert.Contains(snapshot.Failures, item =>
            item.Code == "writer.release_failed"
            && !item.AttributionKnown);
        Assert.Equal(1, snapshot.ExitCode);
    }

    [Fact]
    public void Attached_only_primary_uses_facts_without_recursive_reread()
    {
        var outcome = new DesktopLifecycleOutcome();
        var primary = new SpaceClaimException("space.owner_changed");
        var facts = new SpacesFailureFacts(
            primary,
            [],
            SpacesFailurePhase.OperationReservation,
            "writer.reserve_failed",
            "space.owner_changed");
        SpacesFailureFacts.AttachToOwnedException(primary, facts);

        outcome.RecordFailure(
            DesktopLifecyclePhases.AppStart,
            primary,
            "desktop.app_start_failed");

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Equal("space.owner_changed", snapshot.Primary?.Code);
        Assert.Equal(
            "spaces.operation-reservation",
            snapshot.Primary?.Phase);
        Assert.Null(snapshot.CleanupFailure);
    }

    [Fact]
    public void Structured_release_callsite_marks_all_facts_as_cleanup()
    {
        var outcome = new DesktopLifecycleOutcome();
        var primary = new SpaceClaimException("writer.release_root_changed");
        var cleanup = new IOException("release cleanup");
        var facts = new SpacesFailureFacts(
            primary,
            [cleanup],
            SpacesFailurePhase.SessionRelease,
            "writer.release_failed",
            "writer.release_root_changed");
        var failure = new SpacesFailureAggregateException(facts);

        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyRelease,
            failure,
            "desktop.legacy_release_failed",
            cleanup: true);

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Null(snapshot.Primary);
        Assert.NotNull(snapshot.CleanupFailure);
        Assert.All(
            snapshot.Failures,
            item => Assert.True(item.Cleanup && item.AttributionKnown));
        Assert.Contains(snapshot.Failures, item =>
            item.Code == "writer.release_root_changed"
            && item.Phase == "spaces.session-release");
    }

    [Fact]
    public void Nested_known_facts_keep_leaf_primary_and_all_explicit_cleanups()
    {
        var primary = new InvalidOperationException("opaque primary");
        var innerCleanup = new SpaceClaimException("writer.cleanup_inner");
        var innerFacts = new SpacesFailureFacts(
            primary,
            [innerCleanup],
            SpacesFailurePhase.SessionRelease,
            "writer.release_failed",
            "space.actual_primary");
        var innerWrapper = new SpacesFailureAggregateException(innerFacts);
        var outerCleanup = new SpaceClaimException("writer.cleanup_outer");
        var outerFacts = new SpacesFailureFacts(
            innerWrapper,
            [outerCleanup],
            SpacesFailurePhase.StartupAdmission,
            "writer.startup_failed");
        var outcome = new DesktopLifecycleOutcome();

        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyAdmission,
            new SpacesFailureAggregateException(outerFacts),
            "desktop.legacy_admission_failed");

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Equal("space.actual_primary", snapshot.Primary?.Code);
        Assert.Equal("spaces.session-release", snapshot.Primary?.Phase);
        Assert.Equal(
            "System.InvalidOperationException",
            snapshot.Primary?.ExceptionType);
        Assert.Contains(snapshot.Failures, item =>
            item.Cleanup
            && item.AttributionKnown
            && item.Code == "writer.cleanup_inner");
        Assert.Contains(snapshot.Failures, item =>
            item.Cleanup
            && item.AttributionKnown
            && item.Code == "writer.cleanup_outer");
    }

    [Fact]
    public void Nested_only_cleanup_facts_are_collected_without_inventing_primary()
    {
        var innerCleanup = new SpaceClaimException("writer.cleanup_inner");
        var innerFacts = new SpacesFailureFacts(
            null,
            [innerCleanup],
            SpacesFailurePhase.SessionRelease,
            "writer.release_failed");
        var innerWrapper = new SpacesFailureAggregateException(innerFacts);
        var outerCleanup = new SpaceClaimException("writer.cleanup_outer");
        var outerFacts = new SpacesFailureFacts(
            innerWrapper,
            [outerCleanup],
            SpacesFailurePhase.StartupAdmission,
            "writer.startup_failed");
        var outcome = new DesktopLifecycleOutcome();

        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyAdmission,
            new SpacesFailureAggregateException(outerFacts),
            "desktop.legacy_admission_failed");

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Null(snapshot.Primary);
        Assert.Contains(snapshot.Failures, item =>
            item.Cleanup
            && item.AttributionKnown
            && item.Code == "writer.cleanup_inner");
        Assert.Contains(snapshot.Failures, item =>
            item.Cleanup
            && item.AttributionKnown
            && item.Code == "writer.cleanup_outer");
    }

    [Fact]
    public void Cleanup_item_with_explicit_facts_keeps_nested_facts()
    {
        var nestedPrimary = new SpaceClaimException("writer.cleanup_primary");
        var nestedCleanup = new IOException("nested cleanup");
        var nestedFacts = new SpacesFailureFacts(
            nestedPrimary,
            [nestedCleanup],
            SpacesFailurePhase.SessionRelease,
            "writer.release_failed",
            "writer.cleanup_primary");
        var nestedFailure = new SpacesFailureAggregateException(nestedFacts);
        var outerFacts = new SpacesFailureFacts(
            null,
            [nestedFailure],
            SpacesFailurePhase.SessionRelease,
            "writer.release_failed");
        var outcome = new DesktopLifecycleOutcome();

        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyRelease,
            new SpacesFailureAggregateException(outerFacts),
            "desktop.legacy_release_failed",
            cleanup: true);

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Null(snapshot.Primary);
        Assert.Contains(snapshot.Failures, item =>
            item.Cleanup
            && item.Code == "writer.cleanup_primary"
            && item.Phase == "spaces.session-release");
        Assert.Contains(snapshot.Failures, item =>
            item.Cleanup
            && item.Code == "desktop.lifecycle_cleanup_failed"
            && item.ExceptionType == "System.IO.IOException");
    }

    [Fact]
    public void Repeated_known_wrapper_preserves_primary_and_cleanup_edges_once()
    {
        var primary = new SpaceClaimException("space.primary");
        var cleanup = new IOException("inner cleanup");
        var innerFacts = new SpacesFailureFacts(
            primary,
            [cleanup],
            SpacesFailurePhase.SessionRelease,
            "writer.release_failed",
            "space.primary");
        var sharedWrapper = new SpacesFailureAggregateException(innerFacts);
        var outerFacts = new SpacesFailureFacts(
            sharedWrapper,
            [sharedWrapper, sharedWrapper],
            SpacesFailurePhase.StartupAdmission,
            "writer.startup_failed");
        var outcome = new DesktopLifecycleOutcome();

        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyAdmission,
            new SpacesFailureAggregateException(outerFacts),
            "desktop.legacy_admission_failed");

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Equal("space.primary", snapshot.Primary?.Code);
        Assert.Single(snapshot.Failures, item =>
            item.AttributionKnown
            && !item.Cleanup
            && item.Code == "space.primary");
        Assert.Single(snapshot.Failures, item =>
            item.Cleanup
            && item.AttributionKnown
            && item.Code == "writer.release_failed"
            && item.ExceptionType
                == "TraceFold.Media.Application.Spaces.SpacesFailureAggregateException");
    }

    [Fact]
    public void Explicit_facts_depth_is_bounded_and_reported()
    {
        SpacesFailureFacts? nested = null;
        for (int depth = 0; depth < 24; depth++)
        {
            Exception primary = nested is null
                ? new SpaceClaimException("space.leaf")
                : new SpacesFailureAggregateException(nested);
            nested = new SpacesFailureFacts(
                primary,
                [],
                SpacesFailurePhase.OperationPromotion,
                $"writer.chain_{depth}");
        }
        var outcome = new DesktopLifecycleOutcome();

        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyAdmission,
            new SpacesFailureAggregateException(nested!),
            "desktop.legacy_admission_failed");

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Contains(snapshot.Failures, item =>
            item.Code == "desktop.diagnostics.truncated"
            && !item.AttributionKnown);
    }

    [Fact]
    public void Known_primary_with_unknown_phase_stays_unknown()
    {
        var primary = new InvalidOperationException("opaque primary");
        var facts = new SpacesFailureFacts(
            primary,
            [],
            SpacesFailurePhase.Unknown,
            "writer.unknown_boundary");
        SpacesFailureFacts.AttachToOwnedException(primary, facts);
        var outcome = new DesktopLifecycleOutcome();

        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyAdmission,
            primary,
            "desktop.legacy_admission_failed");

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Equal(
            DesktopLifecyclePhases.SpacesUnknown,
            snapshot.Primary?.Phase);
        Assert.Equal(
            DesktopLifecyclePhases.LegacyAdmission,
            Assert.Single(
                snapshot.Failures,
                item => !item.AttributionKnown).Phase);
        Assert.Same(primary, facts.PrimaryFailure);
    }

    [Fact]
    public void Structured_cancellation_keeps_explicit_code_and_original_token()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        OperationCanceledException primary;
        try
        {
            throw new OperationCanceledException(canceled.Token);
        }
        catch (OperationCanceledException exception)
        {
            primary = exception;
        }

        var facts = new SpacesFailureFacts(
            primary,
            [],
            SpacesFailurePhase.StartupAnchor,
            "writer.startup_failed",
            "desktop.operation_cancelled");
        var outcome = new DesktopLifecycleOutcome();
        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyAdmission,
            new SpacesFailureAggregateException(facts),
            "desktop.legacy_admission_failed");

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Equal("desktop.operation_cancelled", snapshot.Primary?.Code);
        Assert.Equal(SpacesFailurePhase.StartupAnchor, facts.PrimaryPhase);
        Assert.Equal(
            canceled.Token,
            Assert.IsType<OperationCanceledException>(
                facts.PrimaryFailure).CancellationToken);
    }

    [Fact]
    public void Unstructured_argument_message_uses_fallback_without_parsing()
    {
        var outcome = new DesktopLifecycleOutcome();

        outcome.RecordFailure(
            DesktopLifecyclePhases.Preferences,
            new ArgumentException(" (not a stable code)", "path"),
            "desktop.preferences_failed");

        DesktopLifecycleFailure failure =
            Assert.Single(outcome.Capture().Failures);
        Assert.Equal("desktop.preferences_failed", failure.Code);
        Assert.True(failure.AttributionKnown);
    }

    [Fact]
    public void Value_equal_cleanup_exceptions_keep_distinct_reference_edges()
    {
        var first = new ValueEqualException("same cleanup");
        var second = new ValueEqualException("same cleanup");
        var facts = new SpacesFailureFacts(
            null,
            [first, second],
            SpacesFailurePhase.SessionRelease,
            "writer.release_failed");
        var outcome = new DesktopLifecycleOutcome();

        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyRelease,
            new SpacesFailureAggregateException(facts),
            "desktop.legacy_release_failed",
            cleanup: true);

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Equal(
            2,
            snapshot.Failures.Count(item =>
                item.Cleanup
                && item.Code == "desktop.lifecycle_cleanup_failed"
                && item.ExceptionType?.EndsWith(
                    "ValueEqualException",
                    StringComparison.Ordinal) == true));
    }

    [Fact]
    public void Value_equal_known_wrappers_with_same_facts_keep_distinct_edges()
    {
        var innerCleanup = new IOException("inner cleanup");
        var innerFacts = new SpacesFailureFacts(
            null,
            [innerCleanup],
            SpacesFailurePhase.SessionRelease,
            "writer.release_failed");
        var first = new ValueEqualKnownException(innerFacts);
        var second = new ValueEqualKnownException(innerFacts);
        var outerFacts = new SpacesFailureFacts(
            null,
            [first, second],
            SpacesFailurePhase.StartupRoles,
            "writer.startup_cleanup_failed");
        var outcome = new DesktopLifecycleOutcome();

        outcome.RecordFailure(
            DesktopLifecyclePhases.LegacyRelease,
            new SpacesFailureAggregateException(outerFacts),
            "desktop.legacy_release_failed",
            cleanup: true);

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Equal(
            2,
            snapshot.Failures.Count(item =>
                item.Cleanup
                && item.AttributionKnown
                && item.Code == "writer.release_failed"
                && item.ExceptionType?.EndsWith(
                    "ValueEqualKnownException",
                    StringComparison.Ordinal) == true));
    }

    [Fact]
    public void Failure_capacity_adds_a_final_truncation_fact()
    {
        var outcome = new DesktopLifecycleOutcome();
        for (int index = 0; index < 40; index++)
        {
            outcome.RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                $"desktop.fixture_{index}");
        }

        DesktopLifecycleSnapshot snapshot = outcome.Capture();

        Assert.Equal(32, snapshot.Failures.Count);
        Assert.Equal(
            "desktop.diagnostics.truncated",
            snapshot.Failures[^1].Code);
        Assert.False(snapshot.Failures[^1].AttributionKnown);
    }

    private sealed class ValueEqualException(string message) : Exception(message)
    {
        public override bool Equals(object? obj) =>
            obj is ValueEqualException other
            && StringComparer.Ordinal.Equals(Message, other.Message);

        public override int GetHashCode() =>
            StringComparer.Ordinal.GetHashCode(Message);
    }

    private sealed class ValueEqualKnownException(
        SpacesFailureFacts facts) : Exception("same known wrapper"), ISpacesFailureFacts
    {
        public SpacesFailureFacts FailureFacts { get; } = facts;

        public override bool Equals(object? obj) =>
            obj is ValueEqualKnownException other
            && StringComparer.Ordinal.Equals(Message, other.Message);

        public override int GetHashCode() =>
            StringComparer.Ordinal.GetHashCode(Message);
    }
}
