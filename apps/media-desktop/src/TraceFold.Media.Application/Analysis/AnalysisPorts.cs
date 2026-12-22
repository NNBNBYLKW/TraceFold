using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

public sealed record AnalysisGrantValidationRequest(
    Guid GrantId,
    AnalysisTargetIdentity Target,
    AnalysisLocator Locator,
    AnalysisCapability Capability,
    DateTimeOffset EvaluatedAtUtc);

/// <summary>
/// Result of checking a historical grant against the current source revision,
/// revocation generation and exact target/locator scope. Merely possessing an
/// AnalysisGrant is not authority.
/// </summary>
public sealed record AnalysisGrantValidationResult(
    AnalysisGrantValidationStatus Status,
    AnalysisGrant? ValidatedGrant,
    long? CurrentSourceRevision,
    long? CurrentRevocationGeneration,
    DateTimeOffset EvaluatedAtUtc,
    string? ReasonCode)
{
    public bool IsValid =>
        Status == AnalysisGrantValidationStatus.Valid
        && ValidatedGrant is { } grant
        && CurrentSourceRevision is not null
        && CurrentRevocationGeneration is not null
        && CurrentSourceRevision == grant.Source.SourceRevision
        && CurrentRevocationGeneration
            == grant.RevocationGeneration
        && EvaluatedAtUtc >= grant.IssuedAtUtc
        && EvaluatedAtUtc < grant.ExpiresAtUtc;
}

public sealed record AnalysisGrantCurrentSource
{
    public AnalysisGrantCurrentSource(
        long sourceRevision,
        long revocationGeneration)
    {
        if (sourceRevision < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sourceRevision),
                "Grant source revisions cannot be negative.");
        }
        if (revocationGeneration < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(revocationGeneration),
                "Grant revocation generations cannot be negative.");
        }
        SourceRevision = sourceRevision;
        RevocationGeneration = revocationGeneration;
    }

    public long SourceRevision { get; }

    public long RevocationGeneration { get; }
}

public static class AnalysisGrantValidationRules
{
    /// <summary>
    /// Evaluates a grant against one already-read current source snapshot. The
    /// async validator owns retrieving that snapshot; this helper performs no I/O.
    /// </summary>
    public static AnalysisGrantValidationResult Evaluate(
        AnalysisGrant? storedGrant,
        AnalysisGrantValidationRequest request,
        AnalysisGrantCurrentSource? currentSource)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (currentSource is null)
        {
            return Unknown(
                "analysis.grant.unknown_current_source",
                null,
                null,
                request.EvaluatedAtUtc);
        }
        if (storedGrant is null || storedGrant.GrantId != request.GrantId)
        {
            return new(
                AnalysisGrantValidationStatus.NotFound,
                ValidatedGrant: null,
                currentSource.SourceRevision,
                currentSource.RevocationGeneration,
                request.EvaluatedAtUtc,
                "analysis.grant.not_found");
        }
        if (storedGrant.Source.SourceRevision != currentSource.SourceRevision)
        {
            return Result(
                AnalysisGrantValidationStatus.SourceChanged,
                "analysis.grant.source_changed",
                currentSource,
                request.EvaluatedAtUtc);
        }
        if (storedGrant.RevocationGeneration
            != currentSource.RevocationGeneration)
        {
            return Result(
                AnalysisGrantValidationStatus.Revoked,
                "analysis.grant.revoked",
                currentSource,
                request.EvaluatedAtUtc);
        }
        if (request.EvaluatedAtUtc < storedGrant.IssuedAtUtc)
        {
            return Unknown(
                "analysis.grant.not_yet_valid",
                currentSource.SourceRevision,
                currentSource.RevocationGeneration,
                request.EvaluatedAtUtc);
        }
        if (request.EvaluatedAtUtc >= storedGrant.ExpiresAtUtc)
        {
            return Result(
                AnalysisGrantValidationStatus.Expired,
                "analysis.grant.expired",
                currentSource,
                request.EvaluatedAtUtc);
        }
        if (storedGrant.Target != request.Target
            || storedGrant.Locator != request.Locator)
        {
            return Result(
                AnalysisGrantValidationStatus.ScopeMismatch,
                "analysis.grant.scope_mismatch",
                currentSource,
                request.EvaluatedAtUtc);
        }
        if (!storedGrant.Capabilities.Contains(request.Capability))
        {
            return Result(
                AnalysisGrantValidationStatus.CapabilityMissing,
                "analysis.grant.capability_missing",
                currentSource,
                request.EvaluatedAtUtc);
        }
        return new(
            AnalysisGrantValidationStatus.Valid,
            storedGrant,
            currentSource.SourceRevision,
            currentSource.RevocationGeneration,
            request.EvaluatedAtUtc,
            ReasonCode: null);
    }

    /// <summary>
    /// Validates the binding used by processors and publish points. The grant
    /// must have come from a current validator snapshot and still cover the
    /// intent's declared dependency versions, locator and capability.
    /// </summary>
    public static bool Covers(
        AnalysisGrantValidationResult? authorization,
        AnalysisIntentIdentity? intent,
        DateTimeOffset evaluatedAtUtc)
    {
        if (authorization is null
            || !authorization.IsValid
            || authorization.ValidatedGrant is not AnalysisGrant grant
            || intent is null
            || grant.GrantId == Guid.Empty
            || grant.Target.SpaceId != intent.SpaceId
            || grant.Target.AssetId != intent.AssetId
            || grant.Locator != intent.Locator
            || !intent.MatchesCurrentInput(grant.Target)
            || !grant.Capabilities.Contains(intent.Processor.Capability)
            || evaluatedAtUtc < authorization.EvaluatedAtUtc
            || evaluatedAtUtc < grant.IssuedAtUtc
            || evaluatedAtUtc >= grant.ExpiresAtUtc)
        {
            return false;
        }
        return true;
    }

    private static AnalysisGrantValidationResult Result(
        AnalysisGrantValidationStatus status,
        string reasonCode,
        AnalysisGrantCurrentSource currentSource,
        DateTimeOffset evaluatedAtUtc) =>
        new(
            status,
            ValidatedGrant: null,
            currentSource.SourceRevision,
            currentSource.RevocationGeneration,
            evaluatedAtUtc,
            reasonCode);

    private static AnalysisGrantValidationResult Unknown(
        string reasonCode,
        long? currentSourceRevision,
        long? currentRevocationGeneration,
        DateTimeOffset evaluatedAtUtc) =>
        new(
            AnalysisGrantValidationStatus.Unknown,
            ValidatedGrant: null,
            currentSourceRevision,
            currentRevocationGeneration,
            evaluatedAtUtc,
            reasonCode);
}

public interface IAnalysisGrantValidator
{
    ValueTask<AnalysisGrantValidationResult> ValidateAsync(
        AnalysisGrantValidationRequest request,
        CancellationToken cancellationToken);
}

public sealed record AnalysisProcessorContext<TInput>(
    AnalysisJobSnapshot Snapshot,
    AnalysisGrantValidationResult Authorization,
    AnalysisGrantSourceGeneration CurrentSourceGeneration,
    TInput Input)
{
    public AnalysisJob Job => Snapshot.Job;
}

public interface IAnalysisProcessor<TInput>
{
    AnalysisProcessorIdentity Identity { get; }

    AnalysisArtifactKind OutputKind { get; }

    ValueTask<AnalysisArtifactDraft> ProcessAsync(
        AnalysisProcessorContext<TInput> context,
        CancellationToken cancellationToken);
}
