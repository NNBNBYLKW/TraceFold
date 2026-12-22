using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Software;

/// <summary>
/// Captures the exact live managed lease for the lifetime of this facade
/// backend. Construction is inert; the lease and producer perform work only
/// after StartAsync.
/// </summary>
internal sealed class ManagedSoftwareLaunchService(
    ISoftwareLaunchProducer producer,
    IRootClaimLease actualManagedLease) : ISoftwareLaunchServiceBackend
{
    private readonly ISoftwareLaunchProducer _producer = producer
        ?? throw new ArgumentNullException(nameof(producer));
    private readonly IRootClaimLease _actualManagedLease =
        actualManagedLease is IManagedSpaceOperations
            ? actualManagedLease
            : throw new InvalidOperationException(
                "software.launch.managed_lease_required");

    public ValueTask<SoftwareLaunchProducerResult> StartAsync(
        SoftwareLaunchProducerRequest request,
        CancellationToken cancellationToken) =>
        new(_producer.StartAsync(_actualManagedLease, request,
            cancellationToken));
}
