namespace TraceFold.Media.Application.Software.Launch;

/// <summary>
/// Narrow application request. It contains no root lease, Host use or other
/// caller-selected capability.
/// </summary>
public sealed record SoftwareLaunchServiceRequest(
    Guid LaunchId,
    Guid AssetId,
    long ExpectedMetadataVersion,
    long ExpectedLifecycleVersion,
    int LaunchOrdinal)
{
    internal SoftwareLaunchProducerRequest ToProducerRequest() =>
        new(LaunchId, AssetId, AssetId, ExpectedMetadataVersion,
            ExpectedLifecycleVersion, LaunchOrdinal);
}

/// <summary>
/// Application result. Run and cleanup ownership are represented by one
/// strongly retained owner rather than detached disposal objects.
/// </summary>
public sealed record SoftwareLaunchServiceResult(
    SoftwareLaunchProducerStatus Status,
    Guid LaunchId,
    SoftwareLaunchLedgerRecord? Record,
    SoftwareLaunchRunOwner? Owner,
    string? ErrorCode = null,
    Exception? PrimaryFailure = null);

/// <summary>
/// Result of joining and draining this service's launch owners. This observes
/// only software-launch ownership; it is not evidence that writers stopped.
/// </summary>
public sealed record SoftwareLaunchServiceCloseObservation(
    bool AllOwnersReleased,
    IReadOnlyList<SoftwareLaunchRunOwner> ActiveOwners,
    IReadOnlyList<Exception> Failures);

public enum SoftwareLaunchServiceObservationState
{
    Observing,
    Completed,
    Unknown,
    Faulted
}

/// <summary>
/// Failure is the current unresolved observation failure. FailureHistory is
/// stable across explicit retries; PrimaryFailure and CleanupFailures preserve
/// their original exception references without conflating the two roles.
/// </summary>
public sealed record SoftwareLaunchServiceObservation(
    Guid LaunchId,
    SoftwareLaunchServiceObservationState State,
    SoftwareLaunchLedgerRecord? Record,
    Exception? Failure = null,
    IReadOnlyList<Exception>? Failures = null,
    Exception? PrimaryFailure = null,
    IReadOnlyList<Exception>? CleanupFailures = null)
{
    public Exception? CurrentFailure => Failure;
    public IReadOnlyList<Exception> FailureHistory =>
        Failures ?? Array.Empty<Exception>();
}

public interface ISoftwareLaunchOwnerGroup : IAsyncDisposable
{
    IReadOnlyList<SoftwareLaunchRunOwner> Owners { get; }

    ValueTask<SoftwareLaunchServiceCloseObservation> DrainAsync(
        CancellationToken cancellationToken);
}

public interface ISoftwareLaunchService : IAsyncDisposable
{
    ValueTask<SoftwareLaunchServiceResult> StartAsync(
        SoftwareLaunchServiceRequest request,
        CancellationToken cancellationToken);

    bool TryGetRunOwner(Guid launchId, out SoftwareLaunchRunOwner? owner);

    ValueTask<SoftwareLaunchServiceCloseObservation> CloseAsync(
        CancellationToken cancellationToken);

    bool TryGetObservationStatus(Guid launchId,
        out SoftwareLaunchServiceObservation? observation);

    ValueTask<SoftwareLaunchServiceObservation> RetryObservationAsync(
        Guid launchId,
        CancellationToken cancellationToken);
}

/// <summary>
/// Infrastructure-only bridge behind the public service. It deliberately does
/// not expose a lease or Host capability to application consumers.
/// </summary>
public interface ISoftwareLaunchServiceBackend
{
    ValueTask<SoftwareLaunchProducerResult> StartAsync(
        SoftwareLaunchProducerRequest request,
        CancellationToken cancellationToken);
}
