using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Spaces;

/// <summary>Pure exception/data definitions only; no filesystem/native/discovery IO.</summary>
public sealed class SpacesFailureFactsTests
{
    [Fact]
    public void Mixed_primary_and_cleanup_preserve_actual_objects_and_explicit_roles()
    {
        Exception primary = ThrownPrimary();
        Exception cleanup = new IOException("opaque cleanup");
        string? stack = primary.StackTrace;
        var facts = new SpacesFailureFacts(primary, [cleanup], SpacesFailurePhase.StartupAdmission,
            "writer.startup_failed", "space.root_conflict");
        var failure = new SpacesFailureAggregateException(facts);
        Assert.Same(primary, failure.FailureFacts.PrimaryFailure);
        Assert.Same(cleanup, Assert.Single(failure.FailureFacts.CleanupFailures));
        Assert.True(facts.PrimaryAttributionKnown);
        Assert.Equal(SpacesFailurePhase.StartupAdmission, facts.PrimaryPhase);
        Assert.Equal("space.root_conflict", facts.PrimaryStableCode);
        Assert.Equal(stack, primary.StackTrace);
        Assert.Contains(primary, failure.InnerExceptions);
        Assert.Contains(cleanup, failure.InnerExceptions);
    }

    [Fact]
    public void Only_cleanup_has_no_invented_primary_and_copies_the_cleanup_list()
    {
        Exception cleanup = new IOException("opaque cleanup");
        Exception[] list = [cleanup];
        var facts = new SpacesFailureFacts(null, list, SpacesFailurePhase.SessionRelease, "writer.release_failed");
        list[0] = new InvalidOperationException();
        Assert.Null(facts.PrimaryFailure);
        Assert.False(facts.PrimaryAttributionKnown);
        Assert.Equal(SpacesFailurePhase.Unknown, facts.PrimaryPhase);
        Assert.Null(facts.PrimaryStableCode);
        Assert.Equal(SpacesFailurePhase.SessionRelease, facts.BoundaryPhase);
        Assert.Same(cleanup, Assert.Single(facts.CleanupFailures));
    }

    [Fact]
    public void Unknown_aggregate_is_not_inner_first_or_flattened_into_known_attribution()
    {
        var opaque = new AggregateException(new IOException("first"), new InvalidOperationException("second"));
        var facts = new SpacesFailureFacts(opaque, [], SpacesFailurePhase.OperationPromotion,
            "writer.promotion_failed", "space.do_not_infer");
        Assert.Same(opaque, facts.PrimaryFailure);
        Assert.False(facts.PrimaryAttributionKnown);
        Assert.Equal(SpacesFailurePhase.Unknown, facts.PrimaryPhase);
        Assert.Null(facts.PrimaryStableCode);
        Assert.Empty(facts.CleanupFailures);
        Assert.Equal(SpacesFailurePhase.OperationPromotion, facts.BoundaryPhase);
    }

    [Fact]
    public void Nested_known_wrapper_preserves_facts_without_reclassifying_its_cleanup_as_primary()
    {
        Exception primary = ThrownPrimary();
        var innerFacts = new SpacesFailureFacts(primary, [new IOException("cleanup")],
            SpacesFailurePhase.SessionRelease, "writer.release_failed", "space.writer_unconfirmed");
        var inner = new SpacesFailureAggregateException(innerFacts);
        var outer = new LegacyStartupException("writer.startup_failed", "startup_admission", null, inner);
        Assert.Same(innerFacts, outer.FailureFacts);
        Assert.Same(primary, outer.FailureFacts.PrimaryFailure);
        Assert.Single(outer.FailureFacts.CleanupFailures);
        Assert.Equal("space.writer_unconfirmed", outer.FailureFacts.PrimaryStableCode);
        Assert.Equal(SpacesFailurePhase.SessionRelease, outer.FailureFacts.PrimaryPhase);
        Assert.Same(inner, outer.InnerException);
    }

    [Fact]
    public void Cancellation_token_and_original_stack_are_retained_in_mixed_failure()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        OperationCanceledException original;
        try { throw new OperationCanceledException(canceled.Token); }
        catch (OperationCanceledException exception) { original = exception; }
        string? stack = original.StackTrace;
        var failure = new SpacesFailureAggregateException(new SpacesFailureFacts(original,
            [new IOException("cleanup")], SpacesFailurePhase.OperationReservation, "writer.reserve_failed"));
        Assert.Same(original, failure.FailureFacts.PrimaryFailure);
        Assert.Equal(canceled.Token, Assert.IsType<OperationCanceledException>(failure.FailureFacts.PrimaryFailure).CancellationToken);
        Assert.Equal(stack, original.StackTrace);
    }

    [Fact]
    public void Unknown_wrapper_and_path_like_codes_stay_unknown_without_message_parsing()
    {
        var opaque = new AggregateException(ThrownPrimary());
        var wrapper = new LegacyStartupException("writer.startup_unavailable", "arbitrary stage", null, opaque);
        Assert.False(wrapper.FailureFacts.PrimaryAttributionKnown);
        Assert.Equal(SpacesFailurePhase.Unknown, wrapper.FailureFacts.PrimaryPhase);
        Assert.Null(wrapper.FailureFacts.PrimaryStableCode);
        var facts = new SpacesFailureFacts(ThrownPrimary(), [], SpacesFailurePhase.StartupRoles,
            @"T:\private\diagnostic", @"C:\user\path");
        Assert.Null(facts.BoundaryStableCode);
        Assert.Null(facts.PrimaryStableCode);
    }

    [Fact]
    public void Owned_single_exception_keeps_type_stack_and_is_read_through_explicit_facts_only()
    {
        Exception original = ThrownPrimary();
        string? stack = original.StackTrace;
        var facts = new SpacesFailureFacts(original, [], SpacesFailurePhase.SessionRelease,
            "writer.release_failed", "space.owner_changed");
        SpacesFailureFacts.AttachToOwnedException(original, facts);
        Assert.True(SpacesFailureFacts.TryRead(original, out SpacesFailureFacts? read));
        Assert.Same(facts, read);
        SpacesFailureFacts actual = Assert.IsType<SpacesFailureFacts>(read);
        Assert.Same(original, actual.PrimaryFailure);
        Assert.IsType<InvalidOperationException>(original);
        Assert.Equal(stack, original.StackTrace);
        Assert.Equal("space.owner_changed", actual.PrimaryStableCode);
        var wrapper = new LegacyStartupException("writer.startup_failed", "startup_admission", null, original);
        Assert.Same(facts, wrapper.FailureFacts);
    }

    [Fact]
    public void Nested_primary_plus_new_cleanup_keeps_both_layers_original_topology()
    {
        Exception primary = ThrownPrimary();
        Exception firstCleanup = new IOException("inner cleanup");
        Exception secondCleanup = new IOException("outer cleanup");
        var innerFacts = new SpacesFailureFacts(primary, [firstCleanup], SpacesFailurePhase.SessionRelease,
            "writer.release_failed", "space.root_changed");
        var inner = new SpacesFailureAggregateException(innerFacts);
        var outer = new SpacesFailureFacts(inner, [secondCleanup], SpacesFailurePhase.StartupAdmission,
            "writer.startup_failed");
        Assert.Same(inner, outer.PrimaryFailure);
        Assert.Same(secondCleanup, Assert.Single(outer.CleanupFailures));
        Assert.Equal(SpacesFailurePhase.StartupAdmission, outer.BoundaryPhase);
        Assert.True(SpacesFailureFacts.TryRead(inner, out SpacesFailureFacts? linked));
        SpacesFailureFacts actual = Assert.IsType<SpacesFailureFacts>(linked);
        Assert.Same(primary, actual.PrimaryFailure);
        Assert.Same(firstCleanup, Assert.Single(actual.CleanupFailures));
        Assert.Equal(SpacesFailurePhase.SessionRelease, actual.PrimaryPhase);
        Assert.Equal("space.root_changed", actual.PrimaryStableCode);
    }

    [Fact]
    public void Only_cleanup_inner_as_outer_primary_does_not_invent_a_primary_or_drop_cleanup_links()
    {
        Exception firstCleanup = new IOException("inner cleanup");
        Exception secondCleanup = new IOException("outer cleanup");
        var innerFacts = new SpacesFailureFacts(null, [firstCleanup], SpacesFailurePhase.SessionRelease, "writer.release_failed");
        var inner = new SpacesFailureAggregateException(innerFacts);
        var outer = new SpacesFailureFacts(inner, [secondCleanup], SpacesFailurePhase.StartupAdmission, "writer.startup_failed");
        Assert.Same(inner, outer.PrimaryFailure);
        Assert.False(outer.PrimaryAttributionKnown);
        Assert.Equal(SpacesFailurePhase.Unknown, outer.PrimaryPhase);
        Assert.Null(outer.PrimaryStableCode);
        Assert.Same(secondCleanup, Assert.Single(outer.CleanupFailures));
        Assert.Null(innerFacts.PrimaryFailure);
        Assert.Same(firstCleanup, Assert.Single(innerFacts.CleanupFailures));
        Assert.Equal(SpacesFailurePhase.SessionRelease, innerFacts.BoundaryPhase);
    }

    [Fact]
    public void Owned_release_facts_as_cleanup_entry_retains_its_actual_primary_cleanup_code_and_phase()
    {
        Exception releasePrimary = ThrownPrimary();
        Exception releaseCleanup = new IOException("release cleanup");
        var releaseFacts = new SpacesFailureFacts(releasePrimary, [releaseCleanup], SpacesFailurePhase.SessionRelease,
            "writer.release_failed", "space.release_changed");
        var release = new SpacesFailureAggregateException(releaseFacts);
        var outer = new SpacesFailureFacts(null, [release], SpacesFailurePhase.StartupRoles, "writer.startup_cleanup_failed");
        Assert.Null(outer.PrimaryFailure);
        Assert.Same(release, Assert.Single(outer.CleanupFailures));
        Assert.Same(releasePrimary, release.FailureFacts.PrimaryFailure);
        Assert.Same(releaseCleanup, Assert.Single(release.FailureFacts.CleanupFailures));
        Assert.Equal("space.release_changed", release.FailureFacts.PrimaryStableCode);
        Assert.Equal(SpacesFailurePhase.SessionRelease, release.FailureFacts.PrimaryPhase);
    }

    private static Exception ThrownPrimary()
    {
        try { throw new InvalidOperationException("opaque primary, never parsed"); }
        catch (Exception exception) { return exception; }
    }
}
