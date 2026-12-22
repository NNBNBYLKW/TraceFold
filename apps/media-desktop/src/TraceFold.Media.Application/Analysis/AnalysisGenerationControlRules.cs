using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

public static class AnalysisGenerationControlFingerprint
{
    public static string Initialize(
        Guid operationId,
        Guid spaceId,
        AnalysisGrantSourceGeneration initialGeneration,
        AnalysisGenerationEventBinding eventBinding)
    {
        ArgumentNullException.ThrowIfNull(initialGeneration);
        ArgumentNullException.ThrowIfNull(eventBinding);
        return Compute(
            "initialize",
            [
                new(
                    "event",
                    EventValue(eventBinding)),
                new(
                    "generation",
                    GenerationValue(initialGeneration)),
                new(
                    "operationId",
                    AnalysisCanonicalValue.FromString(
                        operationId.ToString("N"))),
                new(
                    "spaceId",
                    AnalysisCanonicalValue.FromString(
                        spaceId.ToString("N")))
            ]);
    }

    public static string Advance(
        Guid operationId,
        Guid spaceId,
        AnalysisGenerationDimension dimension,
        AnalysisGrantSourceGeneration expectedGeneration,
        AnalysisGrantSourceGeneration nextGeneration,
        AnalysisGenerationEventBinding eventBinding)
    {
        ArgumentNullException.ThrowIfNull(expectedGeneration);
        ArgumentNullException.ThrowIfNull(nextGeneration);
        ArgumentNullException.ThrowIfNull(eventBinding);
        return Compute(
            "advance",
            [
                new(
                    "dimension",
                    AnalysisCanonicalValue.FromString(
                        dimension.ToString())),
                new(
                    "event",
                    EventValue(eventBinding)),
                new(
                    "expectedGeneration",
                    GenerationValue(expectedGeneration)),
                new(
                    "nextGeneration",
                    GenerationValue(nextGeneration)),
                new(
                    "operationId",
                    AnalysisCanonicalValue.FromString(
                        operationId.ToString("N"))),
                new(
                    "spaceId",
                    AnalysisCanonicalValue.FromString(
                        spaceId.ToString("N")))
            ]);
    }

    private static AnalysisCanonicalValue EventValue(
        AnalysisGenerationEventBinding binding) =>
        AnalysisCanonicalValue.FromObject(
        [
            new(
                "eventId",
                AnalysisCanonicalValue.FromString(
                    binding.EventId.ToString("N"))),
            new(
                "eventSequence",
                AnalysisCanonicalValue.FromInteger(binding.EventSequence)),
            new(
                "kind",
                AnalysisCanonicalValue.FromString(binding.Kind.ToString())),
            new(
                "recordedAtUtcTicks",
                AnalysisCanonicalValue.FromInteger(
                    binding.RecordedAtUtc.UtcTicks)),
            new(
                "spaceId",
                AnalysisCanonicalValue.FromString(
                    binding.SpaceId.ToString("N")))
        ]);

    private static AnalysisCanonicalValue GenerationValue(
        AnalysisGrantSourceGeneration generation) =>
        AnalysisCanonicalValue.FromObject(
        [
            new(
                "restoreGeneration",
                AnalysisCanonicalValue.FromInteger(
                    generation.RestoreGeneration)),
            new(
                "revocationGeneration",
                AnalysisCanonicalValue.FromInteger(
                    generation.RevocationGeneration)),
            new(
                "sourceRevision",
                AnalysisCanonicalValue.FromInteger(
                    generation.SourceRevision)),
            new(
                "spaceId",
                AnalysisCanonicalValue.FromString(
                    generation.SpaceId.ToString("N")))
        ]);

    private static string Compute(
        string operation,
        IEnumerable<KeyValuePair<string, AnalysisCanonicalValue>> fields)
    {
        string canonical = AnalysisCanonicalJson.Serialize(
            AnalysisCanonicalValue.FromObject(fields));
        return AnalysisCanonicalJson.ComputeSha256(
            $"tracefold.analysis.generation-control.v1/{operation}\n{canonical}");
    }
}

public enum AnalysisGenerationControlDecisionStatus
{
    Apply,
    Replayed,
    AlreadyInitialized,
    NotInitialized,
    StaleGeneration,
    Conflict,
    Unknown
}

/// <summary>
/// Pure pre-write decision. <see cref="AnalysisGenerationControlDecisionStatus.Apply"/>
/// means that the supplied current-state observations are consistent with the
/// request; it is not a durable success or a live authorization decision.
/// </summary>
public sealed record AnalysisGenerationControlDecision(
    AnalysisGenerationControlDecisionStatus Status,
    AnalysisGenerationControlRecord? ExistingRecord,
    string? ReasonCode);

public static class AnalysisGenerationControlRules
{
    public static AnalysisGenerationControlDecision EvaluateInitialize(
        AnalysisGenerationOperationLookupResult operationLookup,
        AnalysisGenerationCurrentReadResult currentLookup,
        AnalysisGenerationInitializeRequest request)
    {
        ArgumentNullException.ThrowIfNull(operationLookup);
        ArgumentNullException.ThrowIfNull(currentLookup);
        ArgumentNullException.ThrowIfNull(request);
        AnalysisGenerationControlDecision? replay =
            EvaluateReplay(operationLookup, request.OperationId,
                request.SpaceId, request.EffectFingerprint);
        if (replay is not null)
        {
            return replay;
        }
        AnalysisGenerationControlDecision? currentUnknown =
            EvaluateCurrentUnknown(currentLookup);
        if (currentUnknown is not null)
        {
            return currentUnknown;
        }
        if (currentLookup.Status == AnalysisGenerationControlReadStatus.Found)
        {
            if (currentLookup.Generation!.SpaceId != request.SpaceId)
            {
                return new(
                    AnalysisGenerationControlDecisionStatus.Unknown,
                    ExistingRecord: null,
                    AnalysisGenerationControlCode
                        .CurrentGenerationBindingMismatch);
            }
            return new(
                AnalysisGenerationControlDecisionStatus.AlreadyInitialized,
                ExistingRecord: null,
                AnalysisGenerationControlCode.AlreadyInitialized);
        }
        return new(
            AnalysisGenerationControlDecisionStatus.Apply,
            ExistingRecord: null,
            ReasonCode: null);
    }

    public static AnalysisGenerationControlDecision EvaluateAdvance(
        AnalysisGenerationOperationLookupResult operationLookup,
        AnalysisGenerationCurrentReadResult currentLookup,
        AnalysisGenerationAdvanceRequest request)
    {
        ArgumentNullException.ThrowIfNull(operationLookup);
        ArgumentNullException.ThrowIfNull(currentLookup);
        ArgumentNullException.ThrowIfNull(request);
        AnalysisGenerationControlDecision? replay =
            EvaluateReplay(operationLookup, request.OperationId,
                request.SpaceId, request.EffectFingerprint);
        if (replay is not null)
        {
            return replay;
        }
        AnalysisGenerationControlDecision? currentUnknown =
            EvaluateCurrentUnknown(currentLookup);
        if (currentUnknown is not null)
        {
            return currentUnknown;
        }
        if (currentLookup.Status == AnalysisGenerationControlReadStatus.KnownAbsent)
        {
            return new(
                AnalysisGenerationControlDecisionStatus.NotInitialized,
                ExistingRecord: null,
                AnalysisGenerationControlCode.NotInitialized);
        }
        if (currentLookup.Generation!.SpaceId != request.SpaceId)
        {
            return new(
                AnalysisGenerationControlDecisionStatus.Unknown,
                ExistingRecord: null,
                AnalysisGenerationControlCode.CurrentGenerationBindingMismatch);
        }
        if (!currentLookup.Generation.Equals(request.ExpectedGeneration))
        {
            return new(
                AnalysisGenerationControlDecisionStatus.StaleGeneration,
                ExistingRecord: null,
                AnalysisGenerationControlCode.StaleGeneration);
        }
        return new(
            AnalysisGenerationControlDecisionStatus.Apply,
            ExistingRecord: null,
            ReasonCode: null);
    }

    private static AnalysisGenerationControlDecision? EvaluateReplay(
        AnalysisGenerationOperationLookupResult operationLookup,
        Guid operationId,
        Guid spaceId,
        string effectFingerprint)
    {
        if (operationLookup.Status
            == AnalysisGenerationOperationLookupStatus.Unknown)
        {
            return new(
                AnalysisGenerationControlDecisionStatus.Unknown,
                ExistingRecord: null,
                operationLookup.ReasonCode
                    ?? AnalysisGenerationControlCode.OperationLookupUnknown);
        }
        if (operationLookup.Status
            == AnalysisGenerationOperationLookupStatus.KnownAbsent)
        {
            return null;
        }
        AnalysisGenerationControlRecord existingOperation =
            operationLookup.Record
            ?? throw new InvalidOperationException(
                "Found operation lookup must contain a record.");
        if (existingOperation.OperationId == operationId
            && existingOperation.SpaceId == spaceId
            && string.Equals(
                existingOperation.EffectFingerprint,
                effectFingerprint,
                StringComparison.Ordinal))
        {
            return new(
                AnalysisGenerationControlDecisionStatus.Replayed,
                existingOperation,
                ReasonCode: null);
        }
        return new(
            AnalysisGenerationControlDecisionStatus.Conflict,
            ExistingRecord: null,
            AnalysisGenerationControlCode.EffectConflict);
    }

    private static AnalysisGenerationControlDecision? EvaluateCurrentUnknown(
        AnalysisGenerationCurrentReadResult currentLookup) =>
        currentLookup.Status == AnalysisGenerationControlReadStatus.Unknown
            ? new(
                AnalysisGenerationControlDecisionStatus.Unknown,
                ExistingRecord: null,
                currentLookup.ReasonCode
                    ?? AnalysisGenerationControlCode
                        .CurrentGenerationReadUnknown)
            : null;
}
