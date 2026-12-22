using TraceFold.Media.Application.Analysis;
using TraceFold.Media.Domain.Analysis;
using Xunit;

namespace TraceFold.Media.Application.Tests.Analysis;

/// <summary>
/// Pure generation-control models and rules. These tests do not read a
/// database, verify a live event, acquire authority or perform a durable CAS.
/// </summary>
public sealed class AnalysisSourceGenerationContractTests
{
    private static readonly Guid SpaceId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherSpaceId =
        Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OperationId =
        Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid EventId =
        Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset ObservedAt =
        new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Initialize_request_binds_event_and_excludes_fresh_observation()
    {
        AnalysisGrantSourceGeneration initial =
            Generation(sourceRevision: 3, restoreGeneration: 2,
                revocationGeneration: 1);
        AnalysisGenerationEventBinding activated = Event(
            AnalysisGenerationEventKind.SpaceActivated,
            eventSequence: 7);
        var request = Initialize(
            initialGeneration: initial,
            eventBinding: activated,
            observedAtUtc: ObservedAt.AddSeconds(1));
        var retried = Initialize(
            initialGeneration: initial,
            eventBinding: activated,
            observedAtUtc: ObservedAt.AddSeconds(2));

        Assert.Equal(OperationId, request.OperationId);
        Assert.Equal(SpaceId, request.SpaceId);
        Assert.Same(initial, request.InitialGeneration);
        Assert.Same(activated, request.EventBinding);
        Assert.Matches("^[0-9A-F]{64}$", request.EffectFingerprint);
        Assert.Equal(request.EffectFingerprint, retried.EffectFingerprint);
        Assert.Equal(
            AnalysisGenerationControlFingerprint.Initialize(
                OperationId,
                SpaceId,
                initial,
                activated),
            request.EffectFingerprint);

        var changedOperation = Initialize(
            operationId: Guid.NewGuid(),
            initialGeneration: initial,
            eventBinding: activated);
        var changedGeneration = Initialize(
            initialGeneration:
                Generation(sourceRevision: 4, restoreGeneration: 2,
                    revocationGeneration: 1),
            eventBinding: activated);
        var changedEvent = Initialize(
            initialGeneration: initial,
            eventBinding: Event(
                AnalysisGenerationEventKind.SpaceActivated,
                eventSequence: 8));

        Assert.NotEqual(
            request.EffectFingerprint,
            changedOperation.EffectFingerprint);
        Assert.NotEqual(
            request.EffectFingerprint,
            changedGeneration.EffectFingerprint);
        Assert.NotEqual(
            request.EffectFingerprint,
            changedEvent.EffectFingerprint);
    }

    [Fact]
    public void Initialize_request_and_event_reject_invalid_shape()
    {
        AnalysisGrantSourceGeneration initial = Generation();
        AnalysisGenerationEventBinding activated = Event(
            AnalysisGenerationEventKind.SpaceActivated);

        AssertInvalidRequest(() =>
            _ = Initialize(operationId: Guid.Empty));
        AssertInvalidRequest(() =>
            _ = Initialize(
                initialGeneration: Generation(spaceId: OtherSpaceId)));
        AssertInvalidRequest(() =>
            _ = Initialize(
                eventBinding: Event(
                    AnalysisGenerationEventKind.SpaceActivated,
                    spaceId: OtherSpaceId)));
        AssertInvalidRequest(() =>
            _ = Initialize(
                eventBinding: Event(
                    AnalysisGenerationEventKind.SourceRevisionAdvanced)));
        AssertInvalidRequest(() =>
            _ = Initialize(
                observedAtUtc: ObservedAt.AddTicks(-1)));
        AssertInvalidRequest(() =>
            _ = new AnalysisGenerationInitializeRequest(
                OperationId,
                SpaceId,
                initial,
                activated,
                observedAtUtc: default));

        AssertInvalidEvent(() =>
            _ = Event(
                AnalysisGenerationEventKind.SpaceActivated,
                eventId: Guid.Empty));
        AssertInvalidEvent(() =>
            _ = Event((AnalysisGenerationEventKind)99));
        AssertInvalidEvent(() =>
            _ = Event(
                AnalysisGenerationEventKind.SpaceActivated,
                spaceId: Guid.Empty));
        AssertInvalidEvent(() =>
            _ = Event(
                AnalysisGenerationEventKind.SpaceActivated,
                eventSequence: 0));
        AssertInvalidEvent(() =>
            _ = new AnalysisGenerationEventBinding(
                EventId,
                AnalysisGenerationEventKind.SpaceActivated,
                SpaceId,
                eventSequence: 1,
                recordedAtUtc: default));
    }

    [Theory]
    [InlineData(
        AnalysisGenerationDimension.SourceRevision,
        AnalysisGenerationEventKind.SourceRevisionAdvanced)]
    [InlineData(
        AnalysisGenerationDimension.RestoreGeneration,
        AnalysisGenerationEventKind.RestoreGenerationAdvanced)]
    [InlineData(
        AnalysisGenerationDimension.RevocationGeneration,
        AnalysisGenerationEventKind.RevocationGenerationAdvanced)]
    public void Advance_accepts_one_matching_forward_step(
        AnalysisGenerationDimension dimension,
        AnalysisGenerationEventKind eventKind)
    {
        AnalysisGrantSourceGeneration expected =
            Generation(sourceRevision: 5, restoreGeneration: 4,
                revocationGeneration: 3);
        AnalysisGrantSourceGeneration next = Next(expected, dimension);
        AnalysisGenerationEventBinding binding = Event(eventKind);
        var request = Advance(
            dimension,
            expected,
            next,
            binding,
            observedAtUtc: ObservedAt.AddSeconds(1));
        var retried = Advance(
            dimension,
            expected,
            next,
            binding,
            observedAtUtc: ObservedAt.AddSeconds(2));

        Assert.Equal(dimension, request.Dimension);
        Assert.Same(expected, request.ExpectedGeneration);
        Assert.Same(next, request.NextGeneration);
        Assert.Same(binding, request.EventBinding);
        Assert.Equal(request.EffectFingerprint, retried.EffectFingerprint);
        Assert.Equal(
            AnalysisGenerationControlFingerprint.Advance(
                OperationId,
                SpaceId,
                dimension,
                expected,
                next,
                binding),
            request.EffectFingerprint);
    }

    [Fact]
    public void Advance_rejects_kind_space_direction_and_overflow_errors()
    {
        AnalysisGrantSourceGeneration expected = Generation(
            sourceRevision: 5,
            restoreGeneration: 4,
            revocationGeneration: 3);
        AnalysisGrantSourceGeneration sourceNext =
            Next(expected, AnalysisGenerationDimension.SourceRevision);
        AnalysisGenerationEventBinding sourceEvent =
            Event(AnalysisGenerationEventKind.SourceRevisionAdvanced);

        AssertInvalidRequest(() =>
            _ = Advance(
                AnalysisGenerationDimension.SourceRevision,
                expected,
                sourceNext,
                Event(AnalysisGenerationEventKind.RestoreGenerationAdvanced)));
        AssertInvalidRequest(() =>
            _ = Advance(
                AnalysisGenerationDimension.SourceRevision,
                expected,
                expected,
                sourceEvent));
        AssertInvalidRequest(() =>
            _ = Advance(
                AnalysisGenerationDimension.SourceRevision,
                expected,
                Generation(
                    sourceRevision: 7,
                    restoreGeneration: 4,
                    revocationGeneration: 3),
                sourceEvent));
        AssertInvalidRequest(() =>
            _ = Advance(
                AnalysisGenerationDimension.SourceRevision,
                expected,
                Generation(
                    sourceRevision: 6,
                    restoreGeneration: 5,
                    revocationGeneration: 3),
                sourceEvent));
        AssertInvalidRequest(() =>
            _ = Advance(
                AnalysisGenerationDimension.SourceRevision,
                expected,
                Generation(
                    spaceId: OtherSpaceId,
                    sourceRevision: 6,
                    restoreGeneration: 4,
                    revocationGeneration: 3),
                sourceEvent));
        AssertInvalidRequest(() =>
            _ = Advance(
                AnalysisGenerationDimension.SourceRevision,
                expected,
                sourceNext,
                Event(
                    AnalysisGenerationEventKind.SourceRevisionAdvanced,
                    spaceId: OtherSpaceId)));
        AssertInvalidRequest(() =>
            _ = Advance(
                AnalysisGenerationDimension.SourceRevision,
                expected,
                sourceNext,
                sourceEvent,
                observedAtUtc: ObservedAt.AddTicks(-1)));
        AssertInvalidRequest(() =>
            _ = Advance(
                AnalysisGenerationDimension.SourceRevision,
                Generation(
                    sourceRevision: long.MaxValue,
                    restoreGeneration: 4,
                    revocationGeneration: 3),
                Generation(
                    sourceRevision: long.MaxValue,
                    restoreGeneration: 4,
                    revocationGeneration: 3),
                sourceEvent));
    }

    [Theory]
    [InlineData(
        AnalysisGenerationDimension.SourceRevision,
        AnalysisGenerationEventKind.SourceRevisionAdvanced)]
    [InlineData(
        AnalysisGenerationDimension.RestoreGeneration,
        AnalysisGenerationEventKind.RestoreGenerationAdvanced)]
    [InlineData(
        AnalysisGenerationDimension.RevocationGeneration,
        AnalysisGenerationEventKind.RevocationGenerationAdvanced)]
    public void Advance_rejects_noop_skip_cross_dimension_and_overflow_per_dimension(
        AnalysisGenerationDimension dimension,
        AnalysisGenerationEventKind eventKind)
    {
        AnalysisGrantSourceGeneration expected =
            Generation(sourceRevision: 5, restoreGeneration: 4,
                revocationGeneration: 3);
        AnalysisGenerationEventBinding binding = Event(eventKind);

        AssertInvalidRequest(() =>
            _ = Advance(
                dimension,
                expected,
                expected,
                binding));
        AssertInvalidRequest(() =>
            _ = Advance(
                dimension,
                expected,
                Skip(expected, dimension),
                binding));
        AssertInvalidRequest(() =>
            _ = Advance(
                dimension,
                expected,
                Next(expected, OtherDimension(dimension)),
                binding));

        AnalysisGrantSourceGeneration maximum =
            AtMaximum(expected, dimension);
        AssertInvalidRequest(() =>
            _ = Advance(
                dimension,
                maximum,
                maximum,
                binding));
    }

    [Fact]
    public void Advance_fingerprint_binds_dimension_generations_and_event()
    {
        AnalysisGrantSourceGeneration expected = Generation(
            sourceRevision: 5,
            restoreGeneration: 4,
            revocationGeneration: 3);
        AnalysisGrantSourceGeneration next =
            Next(expected, AnalysisGenerationDimension.SourceRevision);
        AnalysisGenerationEventBinding binding =
            Event(AnalysisGenerationEventKind.SourceRevisionAdvanced);
        string fingerprint =
            AnalysisGenerationControlFingerprint.Advance(
                OperationId,
                SpaceId,
                AnalysisGenerationDimension.SourceRevision,
                expected,
                next,
                binding);

        Assert.Matches("^[0-9A-F]{64}$", fingerprint);
        Assert.NotEqual(
            fingerprint,
            AnalysisGenerationControlFingerprint.Advance(
                OperationId,
                SpaceId,
                AnalysisGenerationDimension.RestoreGeneration,
                expected,
                next,
                binding));
        Assert.NotEqual(
            fingerprint,
            AnalysisGenerationControlFingerprint.Advance(
                OperationId,
                SpaceId,
                AnalysisGenerationDimension.SourceRevision,
                Generation(
                    sourceRevision: 6,
                    restoreGeneration: 4,
                    revocationGeneration: 3),
                next,
                binding));
        Assert.NotEqual(
            fingerprint,
            AnalysisGenerationControlFingerprint.Advance(
                OperationId,
                SpaceId,
                AnalysisGenerationDimension.SourceRevision,
                expected,
                Generation(
                    sourceRevision: 6,
                    restoreGeneration: 5,
                    revocationGeneration: 3),
                binding));
        Assert.NotEqual(
            fingerprint,
            AnalysisGenerationControlFingerprint.Advance(
                OperationId,
                SpaceId,
                AnalysisGenerationDimension.SourceRevision,
                expected,
                next,
                Event(
                    AnalysisGenerationEventKind.SourceRevisionAdvanced,
                    eventSequence: 2)));
    }

    [Fact]
    public void Initialize_decision_distinguishes_replay_absence_and_preexisting()
    {
        AnalysisGenerationInitializeRequest request = Initialize();
        AnalysisGenerationControlRecord record =
            AnalysisGenerationControlRecord.FromInitialize(
                request,
                ObservedAt.AddSeconds(2));
        AnalysisGenerationOperationLookupResult foundOperation =
            AnalysisGenerationOperationLookupResult.Found(record);
        AnalysisGenerationOperationLookupResult absentOperation =
            AnalysisGenerationOperationLookupResult.KnownAbsent();
        AnalysisGenerationOperationLookupResult unknownOperation =
            AnalysisGenerationOperationLookupResult.Unknown(
                AnalysisGenerationControlCode.OperationLookupUnknown);
        AnalysisGenerationCurrentReadResult absentCurrent =
            AnalysisGenerationCurrentReadResult.KnownAbsent();
        AnalysisGenerationCurrentReadResult unknownCurrent =
            AnalysisGenerationCurrentReadResult.Unknown(
                AnalysisGenerationControlCode.CurrentGenerationReadUnknown);
        AnalysisGenerationCurrentReadResult existingCurrent =
            AnalysisGenerationCurrentReadResult.Found(
                Generation(
                    sourceRevision: 10,
                    restoreGeneration: 5,
                    revocationGeneration: 2));
        AnalysisGenerationCurrentReadResult otherSpaceCurrent =
            AnalysisGenerationCurrentReadResult.Found(
                Generation(
                    spaceId: OtherSpaceId,
                    sourceRevision: 10,
                    restoreGeneration: 5,
                    revocationGeneration: 2));

        AnalysisGenerationControlDecision replayed =
            AnalysisGenerationControlRules.EvaluateInitialize(
                foundOperation,
                unknownCurrent,
                request);
        AnalysisGenerationControlDecision conflict =
            AnalysisGenerationControlRules.EvaluateInitialize(
                foundOperation,
                absentCurrent,
                Initialize(
                    eventBinding: Event(
                        AnalysisGenerationEventKind.SpaceActivated,
                        eventSequence: 2)));
        AnalysisGenerationControlDecision apply =
            AnalysisGenerationControlRules.EvaluateInitialize(
                absentOperation,
                absentCurrent,
                request);
        AnalysisGenerationControlDecision alreadyInitialized =
            AnalysisGenerationControlRules.EvaluateInitialize(
                absentOperation,
                existingCurrent,
                request);
        AnalysisGenerationControlDecision currentUnknown =
            AnalysisGenerationControlRules.EvaluateInitialize(
                absentOperation,
                unknownCurrent,
                request);
        AnalysisGenerationControlDecision operationUnknown =
            AnalysisGenerationControlRules.EvaluateInitialize(
                unknownOperation,
                absentCurrent,
                request);
        AnalysisGenerationControlDecision bindingMismatch =
            AnalysisGenerationControlRules.EvaluateInitialize(
                absentOperation,
                otherSpaceCurrent,
                request);

        Assert.Equal(
            AnalysisGenerationControlDecisionStatus.Replayed,
            replayed.Status);
        Assert.Same(record, replayed.ExistingRecord);
        Assert.Null(replayed.ReasonCode);
        Assert.Equal(
            AnalysisGenerationControlDecisionStatus.Conflict,
            conflict.Status);
        Assert.Null(conflict.ExistingRecord);
        Assert.Equal(
            AnalysisGenerationControlCode.EffectConflict,
            conflict.ReasonCode);
        Assert.Equal(
            AnalysisGenerationControlDecisionStatus.Apply,
            apply.Status);
        Assert.Null(apply.ExistingRecord);
        Assert.Null(apply.ReasonCode);
        Assert.Equal(
            AnalysisGenerationControlDecisionStatus.AlreadyInitialized,
            alreadyInitialized.Status);
        Assert.Equal(
            AnalysisGenerationControlCode.AlreadyInitialized,
            alreadyInitialized.ReasonCode);
        Assert.Equal(
            AnalysisGenerationControlDecisionStatus.Unknown,
            currentUnknown.Status);
        Assert.Equal(
            AnalysisGenerationControlCode.CurrentGenerationReadUnknown,
            currentUnknown.ReasonCode);
        Assert.Equal(
            AnalysisGenerationControlDecisionStatus.Unknown,
            operationUnknown.Status);
        Assert.Equal(
            AnalysisGenerationControlCode.OperationLookupUnknown,
            operationUnknown.ReasonCode);
        Assert.Equal(
            AnalysisGenerationControlDecisionStatus.Unknown,
            bindingMismatch.Status);
        Assert.Equal(
            AnalysisGenerationControlCode.CurrentGenerationBindingMismatch,
            bindingMismatch.ReasonCode);
    }

    [Fact]
    public void Advance_decision_replays_before_current_state_checks()
    {
        AnalysisGrantSourceGeneration expected = Generation(
            sourceRevision: 5,
            restoreGeneration: 4,
            revocationGeneration: 3);
        AnalysisGrantSourceGeneration next =
            Next(expected, AnalysisGenerationDimension.SourceRevision);
        AnalysisGenerationAdvanceRequest request = Advance(
            AnalysisGenerationDimension.SourceRevision,
            expected,
            next,
            Event(AnalysisGenerationEventKind.SourceRevisionAdvanced));
        AnalysisGenerationControlRecord record =
            AnalysisGenerationControlRecord.FromAdvance(
                request,
                ObservedAt.AddSeconds(2));
        AnalysisGenerationOperationLookupResult foundOperation =
            AnalysisGenerationOperationLookupResult.Found(record);
        AnalysisGenerationOperationLookupResult absentOperation =
            AnalysisGenerationOperationLookupResult.KnownAbsent();
        AnalysisGenerationOperationLookupResult unknownOperation =
            AnalysisGenerationOperationLookupResult.Unknown(
                AnalysisGenerationControlCode.OperationLookupUnknown);
        AnalysisGenerationCurrentReadResult absentCurrent =
            AnalysisGenerationCurrentReadResult.KnownAbsent();
        AnalysisGenerationCurrentReadResult unknownCurrent =
            AnalysisGenerationCurrentReadResult.Unknown(
                AnalysisGenerationControlCode.CurrentGenerationReadUnknown);
        AnalysisGenerationCurrentReadResult expectedCurrent =
            AnalysisGenerationCurrentReadResult.Found(expected);
        AnalysisGenerationCurrentReadResult nextCurrent =
            AnalysisGenerationCurrentReadResult.Found(next);
        AnalysisGenerationCurrentReadResult otherSpaceCurrent =
            AnalysisGenerationCurrentReadResult.Found(
                Generation(
                    spaceId: OtherSpaceId,
                    sourceRevision: 5,
                    restoreGeneration: 4,
                    revocationGeneration: 3));
        AnalysisGenerationAdvanceRequest conflictRequest = Advance(
            AnalysisGenerationDimension.SourceRevision,
            expected,
            next,
            Event(
                AnalysisGenerationEventKind.SourceRevisionAdvanced,
                eventSequence: 2));

        AnalysisGenerationControlDecision replayed =
            AnalysisGenerationControlRules.EvaluateAdvance(
                foundOperation,
                unknownCurrent,
                request);
        AnalysisGenerationControlDecision conflict =
            AnalysisGenerationControlRules.EvaluateAdvance(
                foundOperation,
                expectedCurrent,
                conflictRequest);
        AnalysisGenerationControlDecision notInitialized =
            AnalysisGenerationControlRules.EvaluateAdvance(
                absentOperation,
                absentCurrent,
                request);
        AnalysisGenerationControlDecision stale =
            AnalysisGenerationControlRules.EvaluateAdvance(
                absentOperation,
                nextCurrent,
                request);
        AnalysisGenerationControlDecision apply =
            AnalysisGenerationControlRules.EvaluateAdvance(
                absentOperation,
                expectedCurrent,
                request);
        AnalysisGenerationControlDecision currentUnknown =
            AnalysisGenerationControlRules.EvaluateAdvance(
                absentOperation,
                unknownCurrent,
                request);
        AnalysisGenerationControlDecision operationUnknown =
            AnalysisGenerationControlRules.EvaluateAdvance(
                unknownOperation,
                absentCurrent,
                request);
        AnalysisGenerationControlDecision bindingMismatch =
            AnalysisGenerationControlRules.EvaluateAdvance(
                absentOperation,
                otherSpaceCurrent,
                request);

        Assert.Equal(
            AnalysisGenerationControlDecisionStatus.Replayed,
            replayed.Status);
        Assert.Same(record, replayed.ExistingRecord);
        Assert.Equal(
            AnalysisGenerationControlDecisionStatus.Conflict,
            conflict.Status);
        Assert.Equal(
            AnalysisGenerationControlCode.EffectConflict,
            conflict.ReasonCode);
        Assert.Equal(
            AnalysisGenerationControlDecisionStatus.NotInitialized,
            notInitialized.Status);
        Assert.Equal(
            AnalysisGenerationControlCode.NotInitialized,
            notInitialized.ReasonCode);
        Assert.Equal(
            AnalysisGenerationControlDecisionStatus.StaleGeneration,
            stale.Status);
        Assert.Equal(
            AnalysisGenerationControlCode.StaleGeneration,
            stale.ReasonCode);
        Assert.Equal(
            AnalysisGenerationControlDecisionStatus.Apply,
            apply.Status);
        Assert.Null(apply.ReasonCode);
        Assert.Equal(
            AnalysisGenerationControlDecisionStatus.Unknown,
            currentUnknown.Status);
        Assert.Equal(
            AnalysisGenerationControlCode.CurrentGenerationReadUnknown,
            currentUnknown.ReasonCode);
        Assert.Equal(
            AnalysisGenerationControlDecisionStatus.Unknown,
            operationUnknown.Status);
        Assert.Equal(
            AnalysisGenerationControlCode.OperationLookupUnknown,
            operationUnknown.ReasonCode);
        Assert.Equal(
            AnalysisGenerationControlDecisionStatus.Unknown,
            bindingMismatch.Status);
        Assert.Equal(
            AnalysisGenerationControlCode.CurrentGenerationBindingMismatch,
            bindingMismatch.ReasonCode);
    }

    [Fact]
    public void Control_record_restore_recomputes_effect_and_rejects_tampering()
    {
        AnalysisGenerationInitializeRequest initialize = Initialize();
        AnalysisGenerationControlRecord initializeRecord =
            AnalysisGenerationControlRecord.FromInitialize(
                initialize,
                ObservedAt.AddSeconds(2));
        AnalysisGenerationControlRecord restoredInitialize =
            AnalysisGenerationControlRecord.Restore(
                initializeRecord.OperationId,
                initializeRecord.Kind,
                initializeRecord.SpaceId,
                initializeRecord.Dimension,
                initializeRecord.PreviousGeneration,
                initializeRecord.Generation,
                initializeRecord.EventBinding,
                initializeRecord.EffectFingerprint,
                initializeRecord.AppliedAtUtc);

        Assert.Equal(initializeRecord, restoredInitialize);
        Assert.Null(restoredInitialize.Dimension);
        Assert.Null(restoredInitialize.PreviousGeneration);

        AnalysisGrantSourceGeneration expected = Generation(
            sourceRevision: 5,
            restoreGeneration: 4,
            revocationGeneration: 3);
        AnalysisGrantSourceGeneration next =
            Next(expected, AnalysisGenerationDimension.RestoreGeneration);
        AnalysisGenerationAdvanceRequest advance = Advance(
            AnalysisGenerationDimension.RestoreGeneration,
            expected,
            next,
            Event(AnalysisGenerationEventKind.RestoreGenerationAdvanced));
        AnalysisGenerationControlRecord advanceRecord =
            AnalysisGenerationControlRecord.FromAdvance(
                advance,
                ObservedAt.AddSeconds(2));
        AnalysisGenerationControlRecord restoredAdvance =
            AnalysisGenerationControlRecord.Restore(
                advanceRecord.OperationId,
                advanceRecord.Kind,
                advanceRecord.SpaceId,
                advanceRecord.Dimension,
                advanceRecord.PreviousGeneration,
                advanceRecord.Generation,
                advanceRecord.EventBinding,
                advanceRecord.EffectFingerprint,
                advanceRecord.AppliedAtUtc);

        Assert.Equal(advanceRecord, restoredAdvance);
        Assert.Equal(expected, restoredAdvance.PreviousGeneration);
        AssertInvalidRequest(() =>
            _ = AnalysisGenerationControlRecord.Restore(
                initializeRecord.OperationId,
                initializeRecord.Kind,
                initializeRecord.SpaceId,
                initializeRecord.Dimension,
                initializeRecord.PreviousGeneration,
                initializeRecord.Generation,
                initializeRecord.EventBinding,
                new string('B', 64),
                initializeRecord.AppliedAtUtc));
        AssertInvalidRequest(() =>
            _ = AnalysisGenerationControlRecord.Restore(
                initializeRecord.OperationId,
                initializeRecord.Kind,
                initializeRecord.SpaceId,
                AnalysisGenerationDimension.SourceRevision,
                initializeRecord.PreviousGeneration,
                initializeRecord.Generation,
                initializeRecord.EventBinding,
                initializeRecord.EffectFingerprint,
                initializeRecord.AppliedAtUtc));
        AssertInvalidRequest(() =>
            _ = AnalysisGenerationControlRecord.Restore(
                advanceRecord.OperationId,
                advanceRecord.Kind,
                advanceRecord.SpaceId,
                advanceRecord.Dimension,
                previousGeneration: null,
                advanceRecord.Generation,
                advanceRecord.EventBinding,
                advanceRecord.EffectFingerprint,
                advanceRecord.AppliedAtUtc));
        AssertInvalidRequest(() =>
            _ = AnalysisGenerationControlRecord.FromInitialize(
                initialize,
                initialize.ObservedAtUtc.AddTicks(-1)));
        AssertInvalidRequest(() =>
            _ = AnalysisGenerationControlRecord.FromAdvance(
                advance,
                advance.ObservedAtUtc.AddTicks(-1)));
    }

    [Fact]
    public void Control_result_factories_keep_success_failure_and_unknown_typed()
    {
        AnalysisGenerationInitializeRequest initializeRequest = Initialize();
        AnalysisGenerationControlRecord initializeRecord =
            AnalysisGenerationControlRecord.FromInitialize(
                initializeRequest,
                ObservedAt.AddSeconds(2));
        AnalysisGrantSourceGeneration expected =
            Generation(sourceRevision: 5, restoreGeneration: 4,
                revocationGeneration: 3);
        AnalysisGenerationAdvanceRequest advanceRequest = Advance(
            AnalysisGenerationDimension.SourceRevision,
            expected,
            Next(expected, AnalysisGenerationDimension.SourceRevision),
            Event(AnalysisGenerationEventKind.SourceRevisionAdvanced));
        AnalysisGenerationControlRecord advanceRecord =
            AnalysisGenerationControlRecord.FromAdvance(
                advanceRequest,
                ObservedAt.AddSeconds(2));

        AnalysisGenerationControlResult initialized =
            AnalysisGenerationControlResult.Applied(
                AnalysisGenerationControlStatus.Initialized,
                initializeRecord);
        AnalysisGenerationControlResult advanced =
            AnalysisGenerationControlResult.Applied(
                AnalysisGenerationControlStatus.Advanced,
                advanceRecord);
        AnalysisGenerationControlResult replayedInitialize =
            AnalysisGenerationControlResult.Applied(
                AnalysisGenerationControlStatus.Replayed,
                initializeRecord);
        AnalysisGenerationControlResult replayedAdvance =
            AnalysisGenerationControlResult.Applied(
                AnalysisGenerationControlStatus.Replayed,
                advanceRecord);

        Assert.Equal(
            AnalysisGenerationControlStatus.Initialized,
            initialized.Status);
        Assert.Same(initializeRecord, initialized.Record);
        Assert.Equal(
            AnalysisGenerationControlStatus.Advanced,
            advanced.Status);
        Assert.Same(advanceRecord, advanced.Record);
        Assert.Equal(
            AnalysisGenerationControlStatus.Replayed,
            replayedInitialize.Status);
        Assert.Same(initializeRecord, replayedInitialize.Record);
        Assert.Equal(
            AnalysisGenerationControlStatus.Replayed,
            replayedAdvance.Status);
        Assert.Same(advanceRecord, replayedAdvance.Record);
        AssertInvalidRequest(() =>
            _ = AnalysisGenerationControlResult.Applied(
                AnalysisGenerationControlStatus.Advanced,
                initializeRecord));
        AssertInvalidRequest(() =>
            _ = AnalysisGenerationControlResult.Applied(
                AnalysisGenerationControlStatus.Initialized,
                advanceRecord));

        foreach (AnalysisGenerationControlStatus status in new[]
                 {
                     AnalysisGenerationControlStatus.AlreadyInitialized,
                     AnalysisGenerationControlStatus.NotInitialized,
                     AnalysisGenerationControlStatus.StaleGeneration,
                     AnalysisGenerationControlStatus.Conflict,
                     AnalysisGenerationControlStatus.Unknown
                 })
        {
            AnalysisGenerationControlResult result =
                AnalysisGenerationControlResult.Rejected(
                    status,
                    "typed.failure");
            Assert.Equal(status, result.Status);
            Assert.Null(result.Record);
            Assert.Equal("typed.failure", result.ReasonCode);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _ = AnalysisGenerationControlResult.Applied(
                AnalysisGenerationControlStatus.Conflict,
                initializeRecord));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _ = AnalysisGenerationControlResult.Rejected(
                AnalysisGenerationControlStatus.Initialized,
                "not-a-failure"));
        Assert.ThrowsAny<ArgumentException>(() =>
            _ = AnalysisGenerationControlResult.Rejected(
                AnalysisGenerationControlStatus.Conflict,
                " "));

        AnalysisGenerationCurrentReadResult currentFound =
            AnalysisGenerationCurrentReadResult.Found(Generation());
        AnalysisGenerationCurrentReadResult currentAbsent =
            AnalysisGenerationCurrentReadResult.KnownAbsent();
        AnalysisGenerationCurrentReadResult currentUnknown =
            AnalysisGenerationCurrentReadResult.Unknown(
                AnalysisGenerationControlCode.CurrentGenerationReadUnknown);
        AnalysisGenerationOperationLookupResult operationFound =
            AnalysisGenerationOperationLookupResult.Found(initializeRecord);
        AnalysisGenerationOperationLookupResult operationAbsent =
            AnalysisGenerationOperationLookupResult.KnownAbsent();
        AnalysisGenerationOperationLookupResult operationUnknown =
            AnalysisGenerationOperationLookupResult.Unknown(
                AnalysisGenerationControlCode.OperationLookupUnknown);

        Assert.Equal(
            AnalysisGenerationControlReadStatus.Found,
            currentFound.Status);
        Assert.NotNull(currentFound.Generation);
        Assert.Equal(
            AnalysisGenerationControlReadStatus.KnownAbsent,
            currentAbsent.Status);
        Assert.Null(currentAbsent.Generation);
        Assert.Equal(
            AnalysisGenerationControlReadStatus.Unknown,
            currentUnknown.Status);
        Assert.Null(currentUnknown.Generation);
        Assert.Equal(
            AnalysisGenerationControlCode.CurrentGenerationReadUnknown,
            currentUnknown.ReasonCode);
        Assert.Equal(
            AnalysisGenerationOperationLookupStatus.Found,
            operationFound.Status);
        Assert.Same(initializeRecord, operationFound.Record);
        Assert.Equal(
            AnalysisGenerationOperationLookupStatus.KnownAbsent,
            operationAbsent.Status);
        Assert.Null(operationAbsent.Record);
        Assert.Equal(
            AnalysisGenerationOperationLookupStatus.Unknown,
            operationUnknown.Status);
        Assert.Null(operationUnknown.Record);
        Assert.Equal(
            AnalysisGenerationControlCode.OperationLookupUnknown,
            operationUnknown.ReasonCode);
        Assert.ThrowsAny<ArgumentException>(() =>
            _ = AnalysisGenerationCurrentReadResult.Unknown(" "));
        Assert.ThrowsAny<ArgumentException>(() =>
            _ = AnalysisGenerationOperationLookupResult.Unknown(" "));
    }

    [Fact]
    public void Store_and_boundary_contracts_expose_typed_trust_paths()
    {
        var methods = typeof(IAnalysisGenerationControlStore)
            .GetMethods()
            .ToDictionary(method => method.Name);

        Assert.Equal(4, methods.Count);
        Assert.Equal(
            typeof(Task<AnalysisGenerationOperationLookupResult>),
            methods["FindOperationAsync"].ReturnType);
        Assert.Equal(
            typeof(Task<AnalysisGenerationCurrentReadResult>),
            methods["ReadCurrentAsync"].ReturnType);
        Assert.Equal(
            typeof(Task<AnalysisGenerationControlResult>),
            methods["InitializeIfAbsentAsync"].ReturnType);
        Assert.Equal(
            typeof(Task<AnalysisGenerationControlResult>),
            methods["AdvanceAsync"].ReturnType);
        Assert.Collection(
            methods["FindOperationAsync"].GetParameters(),
            parameter => Assert.Equal(
                typeof(Guid),
                parameter.ParameterType),
            parameter => Assert.Equal(
                typeof(CancellationToken),
                parameter.ParameterType));
        Assert.Collection(
            methods["ReadCurrentAsync"].GetParameters(),
            parameter => Assert.Equal(
                typeof(Guid),
                parameter.ParameterType),
            parameter => Assert.Equal(
                typeof(CancellationToken),
                parameter.ParameterType));
        Assert.Collection(
            methods["InitializeIfAbsentAsync"].GetParameters(),
            parameter => Assert.Equal(
                typeof(AnalysisGenerationInitializeRequest),
                parameter.ParameterType),
            parameter => Assert.Equal(
                typeof(CancellationToken),
                parameter.ParameterType));
        Assert.Collection(
            methods["AdvanceAsync"].GetParameters(),
            parameter => Assert.Equal(
                typeof(AnalysisGenerationAdvanceRequest),
                parameter.ParameterType),
            parameter => Assert.Equal(
                typeof(CancellationToken),
                parameter.ParameterType));

        var verificationMethods =
            typeof(IAnalysisGenerationBoundaryVerifier)
                .GetMethods()
                .ToDictionary(method => method.Name);
        Assert.Equal(2, verificationMethods.Count);
        Assert.Equal(
            typeof(Task<AnalysisGenerationBoundaryVerificationResult>),
            verificationMethods["VerifyInitializeAsync"].ReturnType);
        Assert.Equal(
            typeof(Task<AnalysisGenerationBoundaryVerificationResult>),
            verificationMethods["VerifyAdvanceAsync"].ReturnType);
        Assert.Collection(
            verificationMethods["VerifyInitializeAsync"].GetParameters(),
            parameter => Assert.Equal(
                typeof(AnalysisGenerationInitializeRequest),
                parameter.ParameterType),
            parameter => Assert.Equal(
                typeof(CancellationToken),
                parameter.ParameterType));
        Assert.Collection(
            verificationMethods["VerifyAdvanceAsync"].GetParameters(),
            parameter => Assert.Equal(
                typeof(AnalysisGenerationAdvanceRequest),
                parameter.ParameterType),
            parameter => Assert.Equal(
                typeof(CancellationToken),
                parameter.ParameterType));

        string effectFingerprint = Initialize().EffectFingerprint;
        Guid verificationId = Guid.NewGuid();
        AnalysisGenerationBoundaryVerificationResult verified =
            AnalysisGenerationBoundaryVerificationResult.Verified(
                verificationId,
                effectFingerprint);
        AnalysisGenerationBoundaryVerificationResult unknown =
            AnalysisGenerationBoundaryVerificationResult.Unknown(
                AnalysisGenerationControlCode.Unknown);

        Assert.Equal(
            AnalysisGenerationBoundaryVerificationStatus.Verified,
            verified.Status);
        Assert.Equal(verificationId, verified.VerificationId);
        Assert.Equal(effectFingerprint, verified.EffectFingerprint);
        Assert.Null(verified.ReasonCode);
        Assert.Equal(
            AnalysisGenerationBoundaryVerificationStatus.Unknown,
            unknown.Status);
        Assert.Equal(Guid.Empty, unknown.VerificationId);
        Assert.Null(unknown.EffectFingerprint);
        Assert.Equal(
            AnalysisGenerationControlCode.Unknown,
            unknown.ReasonCode);
        AssertInvalidRequest(() =>
            _ = AnalysisGenerationBoundaryVerificationResult.Verified(
                Guid.Empty,
                effectFingerprint));
        AssertInvalidRequest(() =>
            _ = AnalysisGenerationBoundaryVerificationResult.Verified(
                verificationId,
                "not-a-fingerprint"));
        Assert.ThrowsAny<ArgumentException>(() =>
            _ = AnalysisGenerationBoundaryVerificationResult.Unknown(" "));
    }

    private static AnalysisGrantSourceGeneration Generation(
        Guid? spaceId = null,
        long sourceRevision = 5,
        long restoreGeneration = 4,
        long revocationGeneration = 3) =>
        new(
            spaceId ?? SpaceId,
            sourceRevision,
            restoreGeneration,
            revocationGeneration);

    private static AnalysisGenerationEventBinding Event(
        AnalysisGenerationEventKind kind,
        Guid? eventId = null,
        Guid? spaceId = null,
        long eventSequence = 1,
        DateTimeOffset? recordedAtUtc = null) =>
        new(
            eventId ?? EventId,
            kind,
            spaceId ?? SpaceId,
            eventSequence,
            recordedAtUtc ?? ObservedAt);

    private static AnalysisGenerationInitializeRequest Initialize(
        Guid? operationId = null,
        AnalysisGrantSourceGeneration? initialGeneration = null,
        AnalysisGenerationEventBinding? eventBinding = null,
        DateTimeOffset? observedAtUtc = null) =>
        new(
            operationId ?? OperationId,
            SpaceId,
            initialGeneration ?? Generation(sourceRevision: 0),
            eventBinding ?? Event(AnalysisGenerationEventKind.SpaceActivated),
            observedAtUtc ?? ObservedAt.AddSeconds(1));

    private static AnalysisGenerationAdvanceRequest Advance(
        AnalysisGenerationDimension dimension,
        AnalysisGrantSourceGeneration expectedGeneration,
        AnalysisGrantSourceGeneration? nextGeneration = null,
        AnalysisGenerationEventBinding? eventBinding = null,
        DateTimeOffset? observedAtUtc = null) =>
        new(
            OperationId,
            SpaceId,
            dimension,
            expectedGeneration,
            nextGeneration ?? Next(expectedGeneration, dimension),
            eventBinding ?? Event(EventKind(dimension)),
            observedAtUtc ?? ObservedAt.AddSeconds(1));

    private static AnalysisGrantSourceGeneration Next(
        AnalysisGrantSourceGeneration expected,
        AnalysisGenerationDimension dimension) =>
        dimension switch
        {
            AnalysisGenerationDimension.SourceRevision => new(
                expected.SpaceId,
                checked(expected.SourceRevision + 1),
                expected.RestoreGeneration,
                expected.RevocationGeneration),
            AnalysisGenerationDimension.RestoreGeneration => new(
                expected.SpaceId,
                expected.SourceRevision,
                checked(expected.RestoreGeneration + 1),
                expected.RevocationGeneration),
            AnalysisGenerationDimension.RevocationGeneration => new(
                expected.SpaceId,
                expected.SourceRevision,
                expected.RestoreGeneration,
                checked(expected.RevocationGeneration + 1)),
            _ => throw new ArgumentOutOfRangeException(nameof(dimension))
        };

    private static AnalysisGrantSourceGeneration Skip(
        AnalysisGrantSourceGeneration expected,
        AnalysisGenerationDimension dimension) =>
        dimension switch
        {
            AnalysisGenerationDimension.SourceRevision => new(
                expected.SpaceId,
                expected.SourceRevision + 2,
                expected.RestoreGeneration,
                expected.RevocationGeneration),
            AnalysisGenerationDimension.RestoreGeneration => new(
                expected.SpaceId,
                expected.SourceRevision,
                expected.RestoreGeneration + 2,
                expected.RevocationGeneration),
            AnalysisGenerationDimension.RevocationGeneration => new(
                expected.SpaceId,
                expected.SourceRevision,
                expected.RestoreGeneration,
                expected.RevocationGeneration + 2),
            _ => throw new ArgumentOutOfRangeException(nameof(dimension))
        };

    private static AnalysisGrantSourceGeneration AtMaximum(
        AnalysisGrantSourceGeneration source,
        AnalysisGenerationDimension dimension) =>
        dimension switch
        {
            AnalysisGenerationDimension.SourceRevision => new(
                source.SpaceId,
                long.MaxValue,
                source.RestoreGeneration,
                source.RevocationGeneration),
            AnalysisGenerationDimension.RestoreGeneration => new(
                source.SpaceId,
                source.SourceRevision,
                long.MaxValue,
                source.RevocationGeneration),
            AnalysisGenerationDimension.RevocationGeneration => new(
                source.SpaceId,
                source.SourceRevision,
                source.RestoreGeneration,
                long.MaxValue),
            _ => throw new ArgumentOutOfRangeException(nameof(dimension))
        };

    private static AnalysisGenerationDimension OtherDimension(
        AnalysisGenerationDimension dimension) =>
        dimension switch
        {
            AnalysisGenerationDimension.SourceRevision =>
                AnalysisGenerationDimension.RestoreGeneration,
            AnalysisGenerationDimension.RestoreGeneration =>
                AnalysisGenerationDimension.RevocationGeneration,
            AnalysisGenerationDimension.RevocationGeneration =>
                AnalysisGenerationDimension.SourceRevision,
            _ => throw new ArgumentOutOfRangeException(nameof(dimension))
        };

    private static AnalysisGenerationEventKind EventKind(
        AnalysisGenerationDimension dimension) =>
        dimension switch
        {
            AnalysisGenerationDimension.SourceRevision =>
                AnalysisGenerationEventKind.SourceRevisionAdvanced,
            AnalysisGenerationDimension.RestoreGeneration =>
                AnalysisGenerationEventKind.RestoreGenerationAdvanced,
            AnalysisGenerationDimension.RevocationGeneration =>
                AnalysisGenerationEventKind.RevocationGenerationAdvanced,
            _ => throw new ArgumentOutOfRangeException(nameof(dimension))
        };

    private static void AssertInvalidRequest(Action action)
    {
        AnalysisContractException error =
            Assert.Throws<AnalysisContractException>(action);
        Assert.Equal(AnalysisContractCode.InvalidGrant, error.Code);
        Assert.Equal(AnalysisGenerationControlCode.InvalidRequest, error.Message);
    }

    private static void AssertInvalidEvent(Action action)
    {
        AnalysisContractException error =
            Assert.Throws<AnalysisContractException>(action);
        Assert.Equal(AnalysisContractCode.InvalidGrant, error.Code);
        Assert.Equal(AnalysisContractCode.InvalidGrant, error.Message);
    }
}
