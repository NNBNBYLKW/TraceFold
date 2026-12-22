using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

public static class AnalysisGenerationControlCode
{
    public const string InvalidRequest =
        "analysis.generation.invalid_request";
    public const string EffectConflict =
        "analysis.generation.effect_conflict";
    public const string AlreadyInitialized =
        "analysis.generation.already_initialized";
    public const string NotInitialized =
        "analysis.generation.not_initialized";
    public const string StaleGeneration =
        "analysis.generation.stale_generation";
    public const string OperationLookupUnknown =
        "analysis.generation.operation_lookup_unknown";
    public const string CurrentGenerationReadUnknown =
        "analysis.generation.current_generation_read_unknown";
    public const string CurrentGenerationBindingMismatch =
        "analysis.generation.current_generation_binding_mismatch";
    public const string Unknown = "analysis.generation.unknown";
}

public enum AnalysisGenerationControlKind
{
    Initialize,
    Advance
}

public enum AnalysisGenerationDimension
{
    SourceRevision,
    RestoreGeneration,
    RevocationGeneration
}

public enum AnalysisGenerationEventKind
{
    SpaceActivated,
    SourceRevisionAdvanced,
    RestoreGenerationAdvanced,
    RevocationGenerationAdvanced
}

/// <summary>
/// A durable event binding supplied by an active-space or restore-boundary
/// verifier. The public constructor validates data shape only; it is not a
/// capability and does not prove that a live event was verified.
/// </summary>
public sealed record AnalysisGenerationEventBinding
{
    public AnalysisGenerationEventBinding(
        Guid eventId,
        AnalysisGenerationEventKind kind,
        Guid spaceId,
        long eventSequence,
        DateTimeOffset recordedAtUtc)
    {
        if (eventId == Guid.Empty
            || !Enum.IsDefined(kind)
            || spaceId == Guid.Empty
            || eventSequence <= 0
            || recordedAtUtc == default)
        {
            throw Invalid();
        }

        EventId = eventId;
        Kind = kind;
        SpaceId = spaceId;
        EventSequence = eventSequence;
        RecordedAtUtc = recordedAtUtc;
    }

    public Guid EventId { get; }

    public AnalysisGenerationEventKind Kind { get; }

    public Guid SpaceId { get; }

    public long EventSequence { get; }

    public DateTimeOffset RecordedAtUtc { get; }

    private static AnalysisContractException Invalid() =>
        new(AnalysisContractCode.InvalidGrant);
}

public sealed record AnalysisGenerationInitializeRequest
{
    public AnalysisGenerationInitializeRequest(
        Guid operationId,
        Guid spaceId,
        AnalysisGrantSourceGeneration initialGeneration,
        AnalysisGenerationEventBinding eventBinding,
        DateTimeOffset observedAtUtc)
    {
        if (operationId == Guid.Empty
            || spaceId == Guid.Empty
            || initialGeneration is null
            || initialGeneration.SpaceId != spaceId
            || eventBinding is null
            || eventBinding.SpaceId != spaceId
            || eventBinding.Kind != AnalysisGenerationEventKind.SpaceActivated
            || observedAtUtc == default
            || observedAtUtc < eventBinding.RecordedAtUtc)
        {
            throw Invalid();
        }

        OperationId = operationId;
        SpaceId = spaceId;
        InitialGeneration = initialGeneration;
        EventBinding = eventBinding;
        ObservedAtUtc = observedAtUtc;
        EffectFingerprint = AnalysisGenerationControlFingerprint.Initialize(
            operationId,
            spaceId,
            initialGeneration,
            eventBinding);
    }

    public Guid OperationId { get; }

    public Guid SpaceId { get; }

    public AnalysisGrantSourceGeneration InitialGeneration { get; }

    public AnalysisGenerationEventBinding EventBinding { get; }

    /// <summary>
    /// Fresh observation time. It is intentionally excluded from the effect
    /// fingerprint.
    /// </summary>
    public DateTimeOffset ObservedAtUtc { get; }

    public string EffectFingerprint { get; }

    private static AnalysisContractException Invalid() =>
        new(
            AnalysisContractCode.InvalidGrant,
            AnalysisGenerationControlCode.InvalidRequest);
}

public sealed record AnalysisGenerationAdvanceRequest
{
    public AnalysisGenerationAdvanceRequest(
        Guid operationId,
        Guid spaceId,
        AnalysisGenerationDimension dimension,
        AnalysisGrantSourceGeneration expectedGeneration,
        AnalysisGrantSourceGeneration nextGeneration,
        AnalysisGenerationEventBinding eventBinding,
        DateTimeOffset observedAtUtc)
    {
        if (operationId == Guid.Empty
            || spaceId == Guid.Empty
            || !Enum.IsDefined(dimension)
            || expectedGeneration is null
            || nextGeneration is null
            || expectedGeneration.SpaceId != spaceId
            || nextGeneration.SpaceId != spaceId
            || eventBinding is null
            || eventBinding.SpaceId != spaceId
            || !Matches(dimension, eventBinding.Kind)
            || !IsSingleForwardStep(dimension, expectedGeneration, nextGeneration)
            || observedAtUtc == default
            || observedAtUtc < eventBinding.RecordedAtUtc)
        {
            throw Invalid();
        }

        OperationId = operationId;
        SpaceId = spaceId;
        Dimension = dimension;
        ExpectedGeneration = expectedGeneration;
        NextGeneration = nextGeneration;
        EventBinding = eventBinding;
        ObservedAtUtc = observedAtUtc;
        EffectFingerprint = AnalysisGenerationControlFingerprint.Advance(
            operationId,
            spaceId,
            dimension,
            expectedGeneration,
            nextGeneration,
            eventBinding);
    }

    public Guid OperationId { get; }

    public Guid SpaceId { get; }

    public AnalysisGenerationDimension Dimension { get; }

    public AnalysisGrantSourceGeneration ExpectedGeneration { get; }

    public AnalysisGrantSourceGeneration NextGeneration { get; }

    public AnalysisGenerationEventBinding EventBinding { get; }

    /// <summary>
    /// Fresh observation time. It is intentionally excluded from the effect
    /// fingerprint.
    /// </summary>
    public DateTimeOffset ObservedAtUtc { get; }

    public string EffectFingerprint { get; }

    private static bool Matches(
        AnalysisGenerationDimension dimension,
        AnalysisGenerationEventKind kind) =>
        dimension switch
        {
            AnalysisGenerationDimension.SourceRevision =>
                kind == AnalysisGenerationEventKind.SourceRevisionAdvanced,
            AnalysisGenerationDimension.RestoreGeneration =>
                kind == AnalysisGenerationEventKind.RestoreGenerationAdvanced,
            AnalysisGenerationDimension.RevocationGeneration =>
                kind == AnalysisGenerationEventKind.RevocationGenerationAdvanced,
            _ => false
        };

    private static bool IsSingleForwardStep(
        AnalysisGenerationDimension dimension,
        AnalysisGrantSourceGeneration expected,
        AnalysisGrantSourceGeneration next)
    {
        try
        {
            AnalysisGrantSourceGeneration required = dimension switch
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
                _ => throw Invalid()
            };
            return required.Equals(next);
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private static AnalysisContractException Invalid() =>
        new(
            AnalysisContractCode.InvalidGrant,
            AnalysisGenerationControlCode.InvalidRequest);
}

/// <summary>
/// The durable acknowledgement of one initialize or advance operation. The
/// record is data, not execution authority. A store returns the original record
/// when the operation ID and full effect match.
/// </summary>
public sealed record AnalysisGenerationControlRecord
{
    private AnalysisGenerationControlRecord(
        Guid operationId,
        AnalysisGenerationControlKind kind,
        Guid spaceId,
        AnalysisGenerationDimension? dimension,
        AnalysisGrantSourceGeneration? previousGeneration,
        AnalysisGrantSourceGeneration generation,
        AnalysisGenerationEventBinding eventBinding,
        string effectFingerprint,
        DateTimeOffset appliedAtUtc)
    {
        OperationId = operationId;
        Kind = kind;
        SpaceId = spaceId;
        Dimension = dimension;
        PreviousGeneration = previousGeneration;
        Generation = generation;
        EventBinding = eventBinding;
        EffectFingerprint = effectFingerprint;
        AppliedAtUtc = appliedAtUtc;
    }

    public Guid OperationId { get; }

    public AnalysisGenerationControlKind Kind { get; }

    public Guid SpaceId { get; }

    public AnalysisGenerationDimension? Dimension { get; }

    public AnalysisGrantSourceGeneration? PreviousGeneration { get; }

    public AnalysisGrantSourceGeneration Generation { get; }

    public AnalysisGenerationEventBinding EventBinding { get; }

    public string EffectFingerprint { get; }

    public DateTimeOffset AppliedAtUtc { get; }

    public static AnalysisGenerationControlRecord FromInitialize(
        AnalysisGenerationInitializeRequest request,
        DateTimeOffset appliedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (appliedAtUtc == default || appliedAtUtc < request.ObservedAtUtc)
        {
            throw Invalid();
        }

        return new(
            request.OperationId,
            AnalysisGenerationControlKind.Initialize,
            request.SpaceId,
            dimension: null,
            previousGeneration: null,
            request.InitialGeneration,
            request.EventBinding,
            request.EffectFingerprint,
            appliedAtUtc);
    }

    public static AnalysisGenerationControlRecord FromAdvance(
        AnalysisGenerationAdvanceRequest request,
        DateTimeOffset appliedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (appliedAtUtc == default || appliedAtUtc < request.ObservedAtUtc)
        {
            throw Invalid();
        }

        return new(
            request.OperationId,
            AnalysisGenerationControlKind.Advance,
            request.SpaceId,
            request.Dimension,
            request.ExpectedGeneration,
            request.NextGeneration,
            request.EventBinding,
            request.EffectFingerprint,
            appliedAtUtc);
    }

    public static AnalysisGenerationControlRecord Restore(
        Guid operationId,
        AnalysisGenerationControlKind kind,
        Guid spaceId,
        AnalysisGenerationDimension? dimension,
        AnalysisGrantSourceGeneration? previousGeneration,
        AnalysisGrantSourceGeneration generation,
        AnalysisGenerationEventBinding eventBinding,
        string effectFingerprint,
        DateTimeOffset appliedAtUtc)
    {
        if (operationId == Guid.Empty
            || !Enum.IsDefined(kind)
            || spaceId == Guid.Empty
            || generation is null
            || generation.SpaceId != spaceId
            || eventBinding is null
            || eventBinding.SpaceId != spaceId
            || string.IsNullOrWhiteSpace(effectFingerprint)
            || effectFingerprint.Length != 64
            || !effectFingerprint.All(Uri.IsHexDigit)
            || appliedAtUtc == default
            || appliedAtUtc < eventBinding.RecordedAtUtc)
        {
            throw Invalid();
        }

        string expectedFingerprint;
        if (kind == AnalysisGenerationControlKind.Initialize)
        {
            if (dimension is not null
                || previousGeneration is not null
                || eventBinding.Kind
                    != AnalysisGenerationEventKind.SpaceActivated)
            {
                throw Invalid();
            }
            expectedFingerprint = AnalysisGenerationControlFingerprint.Initialize(
                operationId,
                spaceId,
                generation,
                eventBinding);
        }
        else
        {
            if (dimension is null
                || previousGeneration is null
                || !Matches(dimension.Value, eventBinding.Kind))
            {
                throw Invalid();
            }

            try
            {
                AnalysisGenerationAdvanceRequest valid =
                    new(
                        operationId,
                        spaceId,
                        dimension.Value,
                        previousGeneration,
                        generation,
                        eventBinding,
                        appliedAtUtc);
                expectedFingerprint = valid.EffectFingerprint;
            }
            catch (AnalysisContractException)
            {
                throw Invalid();
            }
        }

        if (!string.Equals(
                effectFingerprint,
                expectedFingerprint,
                StringComparison.Ordinal))
        {
            throw Invalid();
        }

        return new(
            operationId,
            kind,
            spaceId,
            dimension,
            previousGeneration,
            generation,
            eventBinding,
            effectFingerprint,
            appliedAtUtc);
    }

    private static bool Matches(
        AnalysisGenerationDimension dimension,
        AnalysisGenerationEventKind kind) =>
        dimension switch
        {
            AnalysisGenerationDimension.SourceRevision =>
                kind == AnalysisGenerationEventKind.SourceRevisionAdvanced,
            AnalysisGenerationDimension.RestoreGeneration =>
                kind == AnalysisGenerationEventKind.RestoreGenerationAdvanced,
            AnalysisGenerationDimension.RevocationGeneration =>
                kind == AnalysisGenerationEventKind.RevocationGenerationAdvanced,
            _ => false
        };

    private static AnalysisContractException Invalid() =>
        new(
            AnalysisContractCode.InvalidGrant,
            AnalysisGenerationControlCode.InvalidRequest);
}

public enum AnalysisGenerationControlReadStatus
{
    Found,
    KnownAbsent,
    Unknown
}

public sealed record AnalysisGenerationCurrentReadResult
{
    private AnalysisGenerationCurrentReadResult(
        AnalysisGenerationControlReadStatus status,
        AnalysisGrantSourceGeneration? generation,
        string? reasonCode)
    {
        Status = status;
        Generation = generation;
        ReasonCode = reasonCode;
    }

    public AnalysisGenerationControlReadStatus Status { get; }

    public AnalysisGrantSourceGeneration? Generation { get; }

    public string? ReasonCode { get; }

    public static AnalysisGenerationCurrentReadResult Found(
        AnalysisGrantSourceGeneration generation)
    {
        ArgumentNullException.ThrowIfNull(generation);
        return new(
            AnalysisGenerationControlReadStatus.Found,
            generation,
            reasonCode: null);
    }

    public static AnalysisGenerationCurrentReadResult KnownAbsent() =>
        new(
            AnalysisGenerationControlReadStatus.KnownAbsent,
            generation: null,
            reasonCode: null);

    public static AnalysisGenerationCurrentReadResult Unknown(
        string reasonCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        return new(
            AnalysisGenerationControlReadStatus.Unknown,
            generation: null,
            reasonCode);
    }
}

public enum AnalysisGenerationOperationLookupStatus
{
    Found,
    KnownAbsent,
    Unknown
}

public sealed record AnalysisGenerationOperationLookupResult
{
    private AnalysisGenerationOperationLookupResult(
        AnalysisGenerationOperationLookupStatus status,
        AnalysisGenerationControlRecord? record,
        string? reasonCode)
    {
        Status = status;
        Record = record;
        ReasonCode = reasonCode;
    }

    public AnalysisGenerationOperationLookupStatus Status { get; }

    public AnalysisGenerationControlRecord? Record { get; }

    public string? ReasonCode { get; }

    public static AnalysisGenerationOperationLookupResult Found(
        AnalysisGenerationControlRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new(
            AnalysisGenerationOperationLookupStatus.Found,
            record,
            reasonCode: null);
    }

    public static AnalysisGenerationOperationLookupResult KnownAbsent() =>
        new(
            AnalysisGenerationOperationLookupStatus.KnownAbsent,
            record: null,
            reasonCode: null);

    public static AnalysisGenerationOperationLookupResult Unknown(
        string reasonCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        return new(
            AnalysisGenerationOperationLookupStatus.Unknown,
            record: null,
            reasonCode);
    }
}

public enum AnalysisGenerationBoundaryVerificationStatus
{
    Verified,
    Unknown
}

/// <summary>
/// A live active-space or restore-boundary verification receipt. Only a
/// trusted provider composition may treat this as verification evidence; public
/// model construction does not grant authority.
/// </summary>
public sealed record AnalysisGenerationBoundaryVerificationResult
{
    private AnalysisGenerationBoundaryVerificationResult(
        AnalysisGenerationBoundaryVerificationStatus status,
        Guid verificationId,
        string? effectFingerprint,
        string? reasonCode)
    {
        Status = status;
        VerificationId = verificationId;
        EffectFingerprint = effectFingerprint;
        ReasonCode = reasonCode;
    }

    public AnalysisGenerationBoundaryVerificationStatus Status { get; }

    public Guid VerificationId { get; }

    public string? EffectFingerprint { get; }

    public string? ReasonCode { get; }

    public static AnalysisGenerationBoundaryVerificationResult Verified(
        Guid verificationId,
        string effectFingerprint)
    {
        if (verificationId == Guid.Empty
            || string.IsNullOrWhiteSpace(effectFingerprint)
            || effectFingerprint.Length != 64
            || !effectFingerprint.All(Uri.IsHexDigit))
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidGrant,
                AnalysisGenerationControlCode.InvalidRequest);
        }
        return new(
            AnalysisGenerationBoundaryVerificationStatus.Verified,
            verificationId,
            effectFingerprint,
            reasonCode: null);
    }

    public static AnalysisGenerationBoundaryVerificationResult Unknown(
        string reasonCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        return new(
            AnalysisGenerationBoundaryVerificationStatus.Unknown,
            verificationId: Guid.Empty,
            effectFingerprint: null,
            reasonCode);
    }
}

public enum AnalysisGenerationControlStatus
{
    Initialized,
    Advanced,
    Replayed,
    AlreadyInitialized,
    NotInitialized,
    StaleGeneration,
    Conflict,
    Unknown
}

public sealed record AnalysisGenerationControlResult
{
    private AnalysisGenerationControlResult(
        AnalysisGenerationControlStatus status,
        AnalysisGenerationControlRecord? record,
        string? reasonCode)
    {
        Status = status;
        Record = record;
        ReasonCode = reasonCode;
    }

    public AnalysisGenerationControlStatus Status { get; }

    public AnalysisGenerationControlRecord? Record { get; }

    public string? ReasonCode { get; }

    public static AnalysisGenerationControlResult Applied(
        AnalysisGenerationControlStatus status,
        AnalysisGenerationControlRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (status is not (
                AnalysisGenerationControlStatus.Initialized
                or AnalysisGenerationControlStatus.Advanced
                or AnalysisGenerationControlStatus.Replayed))
        {
            throw new ArgumentOutOfRangeException(nameof(status));
        }
        if ((status == AnalysisGenerationControlStatus.Initialized
                && record.Kind != AnalysisGenerationControlKind.Initialize)
            || (status == AnalysisGenerationControlStatus.Advanced
                && record.Kind != AnalysisGenerationControlKind.Advance))
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidGrant,
                AnalysisGenerationControlCode.InvalidRequest);
        }
        return new(status, record, reasonCode: null);
    }

    public static AnalysisGenerationControlResult Rejected(
        AnalysisGenerationControlStatus status,
        string reasonCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        if (status is not (
                AnalysisGenerationControlStatus.AlreadyInitialized
                or AnalysisGenerationControlStatus.NotInitialized
                or AnalysisGenerationControlStatus.StaleGeneration
                or AnalysisGenerationControlStatus.Conflict
                or AnalysisGenerationControlStatus.Unknown))
        {
            throw new ArgumentOutOfRangeException(nameof(status));
        }
        return new(status, record: null, reasonCode);
    }
}
