using TraceFold.Media.Application.Library;
using TraceFold.Media.Domain.Analysis;

namespace TraceFold.Media.Application.Analysis;

public enum AnalysisConsentCommandStatus
{
    Unknown = 0,
    Committed = 1,
    Declined = 2,
    Rejected = 3,

    /// <summary>
    /// The original operation receipt was replayed without a new write or
    /// current authority.
    /// </summary>
    HistoricalReplay = 4
}

public enum AnalysisConsentReviewDecision
{
    Unknown = 0,
    Decline = 1,
    Accept = 2
}

/// <summary>
/// The only public consent command entry point. The implementation is
/// internal and must derive operation/source identity itself after validating
/// these untrusted selections.
/// </summary>
public interface IAnalysisConsentCommandService
{
    ValueTask<AnalysisConsentCommandResult> RequestConfirmationAsync(
        IReadOnlyList<LibrarySelectionEntry> selections,
        AnalysisConsentTimePolicy timePolicy,
        CancellationToken cancellationToken);
}

/// <summary>
/// Trusted review presentation port. It is injected once when the internal
/// command service is constructed and is not supplied by the caller.
/// </summary>
public interface IAnalysisConsentReviewDialog
{
    ValueTask<AnalysisConsentReviewDecision> ReviewAsync(
        AnalysisConsentReview review,
        CancellationToken cancellationToken);
}

public sealed record AnalysisConsentReviewTarget
{
    public AnalysisConsentReviewTarget(
        int ordinal,
        Guid assetId,
        string displayName,
        string actualFilename,
        string sourceSha256,
        long metadataVersion,
        long? pageOrderVersion,
        long lifecycleVersion,
        AnalysisWholeAssetLocator locator)
    {
        if (ordinal < 0
            || assetId == Guid.Empty
            || string.IsNullOrWhiteSpace(displayName)
            || string.IsNullOrWhiteSpace(actualFilename)
            || !IsSha256(sourceSha256)
            || metadataVersion < 0
            || pageOrderVersion is <= 0
            || lifecycleVersion <= 0
            || locator is null)
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidGrant);
        }
        Ordinal = ordinal;
        AssetId = assetId;
        DisplayName = displayName;
        ActualFilename = actualFilename;
        SourceSha256 = sourceSha256.ToUpperInvariant();
        MetadataVersion = metadataVersion;
        PageOrderVersion = pageOrderVersion;
        LifecycleVersion = lifecycleVersion;
        Locator = locator;
    }

    public int Ordinal { get; }

    public Guid AssetId { get; }

    /// <summary>Actual display text shown to the user.</summary>
    public string DisplayName { get; }

    public string ActualFilename { get; }

    public string SourceSha256 { get; }

    public long MetadataVersion { get; }

    public long? PageOrderVersion { get; }

    public long LifecycleVersion { get; }

    public AnalysisWholeAssetLocator Locator { get; }

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

public sealed record AnalysisConsentReview
{
    public AnalysisConsentReview(
        Guid operationId,
        AnalysisConsentSourceKey source,
        long expectedAuthorizationRevision,
        AnalysisGrantSourceGeneration expectedGeneration,
        AnalysisConsentHeadState? currentHeadState,
        IEnumerable<AnalysisConsentReviewTarget> targets,
        AnalysisConsentTimePolicy timePolicy,
        DateTimeOffset observedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(expectedGeneration);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(timePolicy);
        AnalysisConsentReviewTarget[] copied = targets.ToArray();
        if (operationId == Guid.Empty
            || source.Kind
                != AnalysisGrantSourceKind.ExplicitAssetSelection
            || expectedGeneration.SpaceId != source.SpaceId
            || expectedAuthorizationRevision < 0
            || expectedAuthorizationRevision
                > AnalysisConsentRevisionLimits.MaximumAuthorizationRevision
            || copied.Length == 0
            || copied.Any(target => target is null)
            || copied.GroupBy(target => target.AssetId).Any(
                group => group.Count() != 1)
            || copied.GroupBy(target => target.Ordinal).Any(
                group => group.Count() != 1)
            || (currentHeadState is AnalysisConsentHeadState state
                && !Enum.IsDefined(state))
            || observedAtUtc == default
            || observedAtUtc.Offset != TimeSpan.Zero)
        {
            throw new AnalysisContractException(
                AnalysisContractCode.InvalidGrant);
        }

        OperationId = operationId;
        Source = source;
        ExpectedAuthorizationRevision = expectedAuthorizationRevision;
        ExpectedGeneration = expectedGeneration;
        CurrentHeadState = currentHeadState;
        Targets = Array.AsReadOnly(copied
            .OrderBy(target => target.Ordinal)
            .ToArray());
        TimePolicy = timePolicy;
        ObservedAtUtc = observedAtUtc;
    }

    public Guid OperationId { get; }

    public AnalysisConsentSourceKey Source { get; }

    public long ExpectedAuthorizationRevision { get; }

    public AnalysisGrantSourceGeneration ExpectedGeneration { get; }

    public AnalysisConsentHeadState? CurrentHeadState { get; }

    public IReadOnlyList<AnalysisConsentReviewTarget> Targets { get; }

    public AnalysisCapability Capability =>
        AnalysisCapability.MetadataRuleCandidates;

    public AnalysisConsentTimePolicy TimePolicy { get; }

    public DateTimeOffset ObservedAtUtc { get; }
}

public sealed record AnalysisConsentCommandResult(
    AnalysisConsentCommandStatus Status,
    Guid? OperationId,
    AnalysisConsentOperationReceipt? Receipt,
    string? ReasonCode);
