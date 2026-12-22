using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Desktop.Lifecycle;

/// <summary>
/// App-root recovery owner. It discovers durable migration checkpoints without
/// an admitted managed source Host and retains a private recovery use until the
/// selected adapter has activated exactly one recovered Host.
/// </summary>
public sealed class DesktopManagedSpaceMigrationRecoveryRoot
    : IDesktopManagedSpaceMigrationRecoveryController,
      IAsyncDisposable
{
    private readonly AppDataPaths _paths;
    private readonly JsonRootClaimCoordinator _spaceCoordinator;
    private readonly IRootIdentityProbe _identityProbe;
    private readonly DesktopManagedSpaceMaintenanceLifetime _lifetime;
    private readonly IManagedSpaceMigrationRecoveryReviewPrompt _reviewPrompt;
    private readonly Func<IRootClaimLease, CancellationToken, Task>
        _activateSourceHost;
    private readonly Func<IRootClaimLease, CancellationToken, Task>
        _activateTargetHost;
    private readonly Func<
        ManagedSpaceMaintenanceOwnership,
        CancellationToken,
        Task> _closeUnconfirmedHost;
    private readonly object _sync = new();
    private ServiceProvider? _services;
    private DesktopManagedSpaceMigrationRecoveryController? _controller;
    private int _active;
    private int _disposed;

    public DesktopManagedSpaceMigrationRecoveryRoot(
        AppDataPaths paths,
        JsonRootClaimCoordinator spaceCoordinator,
        IRootIdentityProbe identityProbe,
        DesktopManagedSpaceMaintenanceLifetime lifetime,
        IManagedSpaceMigrationRecoveryReviewPrompt reviewPrompt,
        Func<IRootClaimLease, CancellationToken, Task> activateSourceHost,
        Func<IRootClaimLease, CancellationToken, Task> activateTargetHost,
        Func<
            ManagedSpaceMaintenanceOwnership,
            CancellationToken,
            Task> closeUnconfirmedHost)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _spaceCoordinator = spaceCoordinator
            ?? throw new ArgumentNullException(nameof(spaceCoordinator));
        _identityProbe = identityProbe
            ?? throw new ArgumentNullException(nameof(identityProbe));
        _lifetime = lifetime
            ?? throw new ArgumentNullException(nameof(lifetime));
        _reviewPrompt = reviewPrompt
            ?? throw new ArgumentNullException(nameof(reviewPrompt));
        _activateSourceHost = activateSourceHost
            ?? throw new ArgumentNullException(nameof(activateSourceHost));
        _activateTargetHost = activateTargetHost
            ?? throw new ArgumentNullException(nameof(activateTargetHost));
        _closeUnconfirmedHost = closeUnconfirmedHost
            ?? throw new ArgumentNullException(nameof(closeUnconfirmedHost));
    }

    public bool IsAvailable
    {
        get
        {
            if (Volatile.Read(ref _disposed) != 0)
                return false;
            try
            {
                _ = EnsureController();
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public bool IsRunning => Volatile.Read(ref _active) != 0;

    public async ValueTask<IReadOnlyList<ManagedSpaceRelocationRecoverySummary>>
        ListAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _lifetime.EnsureActive();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _lifetime.Token);
        return await EnsureController().ListAsync(linked.Token);
    }

    public async Task<ManagedSpaceMigrationRecoveryResult> RecoverAsync(
        ManagedSpaceMigrationRecoveryRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        _lifetime.EnsureActive();
        if (Interlocked.Exchange(ref _active, 1) != 0)
        {
            throw new InvalidOperationException(
                "space.migration.recovery.already_running");
        }

        try
        {
            // The selected recovery use owns the durable operation. Closing the
            // page may stop waiting, but must not release the App-root keeper
            // before activation and confirmation finish.
            return await EnsureController().RecoverAsync(
                request,
                cancellationToken);
        }
        finally
        {
            Interlocked.Exchange(ref _active, 0);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        ServiceProvider? services;
        lock (_sync)
        {
            services = _services;
            _services = null;
            _controller = null;
        }

        Exception? firstFailure = null;
        if (services is not null)
        {
            try
            {
                await services.DisposeAsync();
            }
            catch (Exception exception)
            {
                firstFailure = exception;
            }
        }

        try
        {
            await _lifetime.DisposeAsync();
        }
        catch (Exception exception)
        {
            firstFailure ??= exception;
        }

        if (firstFailure is not null)
            ExceptionDispatchInfo.Capture(firstFailure).Throw();
    }

    private DesktopManagedSpaceMigrationRecoveryController
        EnsureController()
    {
        lock (_sync)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                throw new ObjectDisposedException(
                    nameof(DesktopManagedSpaceMigrationRecoveryRoot));
            }
            if (_controller is not null)
                return _controller;

            var recoveryHost =
                new DesktopManagedSpaceMigrationRecoveryHost(
                    _lifetime,
                    _activateSourceHost,
                    _activateTargetHost,
                    _closeUnconfirmedHost);
            var services = new ServiceCollection();
            DesktopManagedSpaceMigrationRecoveryServices.Add(
                services,
                _paths,
                _spaceCoordinator,
                _identityProbe,
                includeApplicationServices: true);
            services.AddSingleton<IManagedSpaceMigrationRecoveryHost>(
                recoveryHost);

            ServiceProvider provider = services.BuildServiceProvider();
            try
            {
                _ = provider.GetRequiredService<
                    IManagedSpaceMigrationRecoveryService>();
                _controller =
                    new DesktopManagedSpaceMigrationRecoveryController(
                        () => provider.GetRequiredService<
                            IManagedSpaceMigrationRecoveryService>(),
                        _reviewPrompt,
                        _lifetime);
                _services = provider;
                return _controller;
            }
            catch
            {
                provider.Dispose();
                throw;
            }
        }
    }
}
