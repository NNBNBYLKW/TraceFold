namespace TraceFold.Media.Application.Spaces;

public enum OfflineSpaceRootCheckState
{
    Unknown,
    Matched,
    Mismatch
}

/// <summary>
/// One bounded, read-only comparison between a registered whole-space data root
/// and a user-selected directory. This is not a recovered Host, registration,
/// ownership transfer, writer lease, or permission to open the selected root.
/// </summary>
public sealed record OfflineSpaceRootCheckResult
{
    public OfflineSpaceRootCheckResult(
        OfflineSpaceRootCheckState state,
        string reasonCode,
        string? observedCanonicalRoot,
        bool? physicalIdentityMatches,
        bool? descriptorMatches)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        if (observedCanonicalRoot is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(observedCanonicalRoot);
        }
        if (state == OfflineSpaceRootCheckState.Matched
            && (string.IsNullOrWhiteSpace(observedCanonicalRoot)
                || physicalIdentityMatches != true
                || descriptorMatches != true))
        {
            throw new ArgumentException("space.offline_root_check_shape");
        }
        if (state == OfflineSpaceRootCheckState.Mismatch
            && physicalIdentityMatches != false
            && descriptorMatches != false)
        {
            throw new ArgumentException("space.offline_root_check_shape");
        }

        State = state;
        ReasonCode = reasonCode;
        ObservedCanonicalRoot = observedCanonicalRoot;
        PhysicalIdentityMatches = physicalIdentityMatches;
        DescriptorMatches = descriptorMatches;
    }

    public OfflineSpaceRootCheckState State { get; }
    public string ReasonCode { get; }
    public string? ObservedCanonicalRoot { get; }
    public bool? PhysicalIdentityMatches { get; }
    public bool? DescriptorMatches { get; }
}

/// <summary>
/// Compares exactly one registered space with one explicit candidate directory.
/// Implementations must keep the registry and candidate observations read-only
/// and must not return Matched after a concurrent registry/root change.
/// </summary>
public interface IOfflineSpaceRootChecker
{
    ValueTask<OfflineSpaceRootCheckResult> CheckOfflineRootAsync(
        SpaceId spaceId,
        string candidateRoot,
        CancellationToken cancellationToken);
}
