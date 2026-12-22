using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Pages;

namespace TraceFold.Media.Desktop.Lifecycle;

public interface IDesktopManagedSpaceMigrationRecoveryController
{
    bool IsAvailable { get; }
    bool IsRunning { get; }

    ValueTask<IReadOnlyList<ManagedSpaceRelocationRecoverySummary>>
        ListAsync(CancellationToken cancellationToken);

    Task<ManagedSpaceMigrationRecoveryResult> RecoverAsync(
        ManagedSpaceMigrationRecoveryRequest request,
        CancellationToken cancellationToken);
}

public sealed class UnavailableManagedSpaceMigrationRecoveryController
    : IDesktopManagedSpaceMigrationRecoveryController
{
    public bool IsAvailable => false;
    public bool IsRunning => false;

    public ValueTask<IReadOnlyList<ManagedSpaceRelocationRecoverySummary>>
        ListAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<
            IReadOnlyList<ManagedSpaceRelocationRecoverySummary>>([]);
    }

    public Task<ManagedSpaceMigrationRecoveryResult> RecoverAsync(
        ManagedSpaceMigrationRecoveryRequest request,
        CancellationToken cancellationToken)
    {
        _ = request;
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException(
            "space.migration.recovery.unavailable");
    }
}

internal sealed class DesktopManagedSpaceMigrationRecoveryController(
    Func<IManagedSpaceMigrationRecoveryService> serviceFactory,
    IManagedSpaceMigrationRecoveryReviewPrompt reviewPrompt,
    DesktopManagedSpaceMaintenanceLifetime lifetime)
    : IDesktopManagedSpaceMigrationRecoveryController
{
    private int _running;

    public bool IsAvailable => true;
    public bool IsRunning => Volatile.Read(ref _running) != 0;

    public async ValueTask<IReadOnlyList<ManagedSpaceRelocationRecoverySummary>>
        ListAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lifetime.EnsureActive();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            lifetime.Token);
        IManagedSpaceMigrationRecoveryService service =
            serviceFactory()
            ?? throw new InvalidOperationException(
                "space.migration.recovery.service_unavailable");
        return await service.ListAsync(linked.Token);
    }

    public async Task<ManagedSpaceMigrationRecoveryResult> RecoverAsync(
        ManagedSpaceMigrationRecoveryRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        lifetime.EnsureActive();
        if (Interlocked.Exchange(ref _running, 1) != 0)
        {
            throw new InvalidOperationException(
                "space.migration.recovery.already_running");
        }

        try
        {
            IManagedSpaceMigrationRecoveryService service =
                serviceFactory()
                ?? throw new InvalidOperationException(
                    "space.migration.recovery.service_unavailable");
            return await service.RecoverAsync(
                request,
                reviewPrompt.ReviewAsync,
                lifetime.Token);
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }
}
