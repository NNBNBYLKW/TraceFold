using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using TraceFold.Media.Application;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Infrastructure;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Desktop.Lifecycle;

public interface IDesktopManagedSpaceMigrationController
{
    Task<ManagedSpaceMigrationResult> RelocateAsync(
        ManagedSpaceMigrationRequest request,
        CancellationToken cancellationToken);
}

internal sealed class DesktopLaunchMaintenanceRelease
{
    private AppShutdownCoordinator? _coordinator;

    public void Attach(AppShutdownCoordinator coordinator)
    {
        ArgumentNullException.ThrowIfNull(coordinator);
        if (Interlocked.CompareExchange(
                ref _coordinator,
                coordinator,
                null) is not null)
        {
            throw new InvalidOperationException(
                "desktop.migration.launch_release_already_attached");
        }
    }

    public async ValueTask ReleaseAsync(bool releaseConfirmed)
    {
        if (!releaseConfirmed)
            return;
        AppShutdownCoordinator coordinator =
            Volatile.Read(ref _coordinator)
            ?? throw new InvalidOperationException(
                "desktop.migration.launch_release_unbound");
        await coordinator.ReleaseSoftwareLaunchMaintenanceAsync();
    }
}

/// <summary>
/// App-root owner for migration dependencies and review UI. It is created and
/// retained outside the ordinary desktop Host and never resolves services from
/// that Host after its lifetime ends.
/// </summary>
public sealed class DesktopManagedSpaceMigrationRoot
    : IManagedSpaceMigrationService,
      IDesktopManagedSpaceMigrationController,
      IAsyncDisposable
{
    private readonly AppDataPaths _paths;
    private readonly IRootClaimLease _sourceLease;
    private readonly SpaceContext _sourceContext;
    private readonly JsonRootClaimCoordinator _spaceCoordinator;
    private readonly DesktopManagedSpaceMaintenanceLifetime _lifetime;
    private readonly IManagedSpaceMigrationReviewPrompt _reviewPrompt;
    private readonly Func<IRootClaimLease, CancellationToken, Task>
        _activateSourceHost;
    private readonly Func<bool, ValueTask> _releaseLaunchAdmission;
    private readonly Func<
        CancellationToken,
        ValueTask<ManagedSpaceRelocationBeginEligibility>>
        _inspectBeginEligibility;
    private readonly object _sync = new();
    private IDesktopManagedSpaceMigrationHostOperations? _hostOperations;
    private ServiceProvider? _services;
    private IManagedSpaceMigrationService? _service;
    private int _active;
    private int _disposed;

    public DesktopManagedSpaceMigrationRoot(
        AppDataPaths paths,
        IRootClaimLease sourceLease,
        JsonRootClaimCoordinator spaceCoordinator,
        DesktopManagedSpaceMaintenanceLifetime lifetime,
        IManagedSpaceMigrationReviewPrompt reviewPrompt,
        Func<IRootClaimLease, CancellationToken, Task> activateSourceHost,
        Func<bool, ValueTask> releaseLaunchAdmission,
        Func<
            CancellationToken,
            ValueTask<ManagedSpaceRelocationBeginEligibility>>?
            inspectBeginEligibility = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _sourceLease = sourceLease
            ?? throw new ArgumentNullException(nameof(sourceLease));
        _sourceContext = sourceLease.Context;
        _spaceCoordinator = spaceCoordinator
            ?? throw new ArgumentNullException(nameof(spaceCoordinator));
        _lifetime = lifetime
            ?? throw new ArgumentNullException(nameof(lifetime));
        _reviewPrompt = reviewPrompt
            ?? throw new ArgumentNullException(nameof(reviewPrompt));
        _activateSourceHost = activateSourceHost
            ?? throw new ArgumentNullException(nameof(activateSourceHost));
        _releaseLaunchAdmission = releaseLaunchAdmission
            ?? throw new ArgumentNullException(
                nameof(releaseLaunchAdmission));
        _inspectBeginEligibility =
            inspectBeginEligibility
            ?? (cancellationToken =>
                _spaceCoordinator
                    .InspectRelocationBeginEligibilityAsync(
                        _sourceLease,
                        cancellationToken));
    }

    public void AttachHostOperations(
        IDesktopManagedSpaceMigrationHostOperations operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        lock (_sync)
        {
            if (_hostOperations is not null)
            {
                throw new InvalidOperationException(
                    "space.migration.root_host_operations_already_attached");
            }
            _hostOperations = operations;
        }
    }

    public bool IsRunning => Volatile.Read(ref _active) != 0;

    Task<ManagedSpaceMigrationResult>
        IManagedSpaceMigrationService.RelocateAsync(
            ManagedSpaceMigrationRequest request,
            Func<ManagedSpaceMigrationReview, CancellationToken, Task<ManagedSpaceMigrationDecision>>
                confirmReviewAsync,
            CancellationToken cancellationToken)
    {
        _ = confirmReviewAsync;
        return RelocateAsync(request, cancellationToken);
    }

    public async Task<ManagedSpaceMigrationResult> RelocateAsync(
        ManagedSpaceMigrationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        _lifetime.EnsureActive();

        // A page/tab token can stop waiting at its caller, but the App-root
        // maintenance operation itself continues under its own lifetime.
        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
        {
            throw new InvalidOperationException(
                "space.migration.root.already_running");
        }
        Exception? firstFailure = null;
        ManagedSpaceMigrationResult? result = null;
        try
        {
            result = await new DesktopManagedSpaceMigrationController(
                EnsureService,
                _reviewPrompt,
                _spaceCoordinator,
                _sourceContext,
                _lifetime,
                _activateSourceHost,
                _inspectBeginEligibility).RelocateAsync(
                request,
                cancellationToken);
        }
        catch (Exception exception)
        {
            firstFailure = exception;
        }
        finally
        {
            bool releaseConfirmed =
                IsLaunchAdmissionReleaseConfirmed(result, firstFailure);
            bool releaseCompleted = false;
            try
            {
                if (releaseConfirmed)
                {
                    await _releaseLaunchAdmission(true);
                    releaseCompleted = true;
                }
            }
            catch (Exception exception)
            {
                firstFailure ??= exception;
            }
            finally
            {
                if (releaseCompleted)
                    Interlocked.Exchange(ref _active, 0);
            }
        }

        if (firstFailure is not null)
            ExceptionDispatchInfo.Capture(firstFailure).Throw();
        return result!;
    }

    public static bool IsLaunchAdmissionReleaseConfirmed(
        ManagedSpaceMigrationResult? result,
        Exception? failure)
    {
        if (result is not null)
            return true;
        if (failure is ManagedSpaceMigrationPreflightDeclinedException)
            return true;
        if (failure is not ManagedSpaceMigrationServiceException operation)
            return false;
        if (operation.CleanupFailures.Count != 0)
            return false;
        if (operation.Phase == ManagedSpaceMigrationPhase.ValidateRequest)
            return true;

        return operation.Receipt.MaintenanceReleased == true
            && operation.Receipt.JournalFinalized == true;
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
            _service = null;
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

    private IManagedSpaceMigrationService EnsureService()
    {
        lock (_sync)
        {
            if (_service is not null)
                return _service;
            if (_hostOperations is null)
            {
                throw new InvalidOperationException(
                    "space.migration.root_host_operations_unavailable");
            }

            var maintenanceHost = new DesktopManagedSpaceMigrationHost(
                _sourceLease,
                _lifetime);
            maintenanceHost.Attach(_hostOperations);

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(_paths);
            services.AddSingleton(_sourceLease);
            services.AddSingleton(_spaceCoordinator);
            services.AddSingleton(new Lazy<JsonRootClaimCoordinator>(
                () => _spaceCoordinator,
                LazyThreadSafetyMode.ExecutionAndPublication));
            services.AddSingleton<IRootClaimCoordinator>(
                _spaceCoordinator);
            services.AddMediaApplication();
            services.AddMediaManagedSpaceRelocationInfrastructure(
                _spaceCoordinator);
            services.AddSingleton<IManagedSpaceMigrationHost>(
                maintenanceHost);
            services.AddSingleton<IManagedSpaceMigrationService>(
                provider => new ManagedSpaceMigrationService(
                    provider.GetRequiredService<
                        IManagedSpaceMigrationHost>(),
                    provider.GetRequiredService<
                        IManagedSpaceRelocationMaintenanceFactory>(),
                    provider.GetRequiredService<
                        IUserDataRelocationDatabaseSnapshotter>(),
                    provider.GetRequiredService<
                        IUserDataRelocationDatabaseRebinder>(),
                    provider.GetRequiredService<
                        IAudioRelocationTargetBinder>()));

            _services = services.BuildServiceProvider();
            _service = _services.GetRequiredService<
                IManagedSpaceMigrationService>();
            return _service;
        }
    }

}

internal sealed class DesktopManagedSpaceMigrationController(
    Func<IManagedSpaceMigrationService> serviceFactory,
    IManagedSpaceMigrationReviewPrompt reviewPrompt,
    IRootClaimCoordinator rootClaims,
    SpaceContext sourceContext,
    DesktopManagedSpaceMaintenanceLifetime lifetime,
    Func<IRootClaimLease, CancellationToken, Task> activateSourceHost,
    Func<
        CancellationToken,
        ValueTask<ManagedSpaceRelocationBeginEligibility>>?
        inspectBeginEligibility = null)
    : IDesktopManagedSpaceMigrationController
{
    public async Task<ManagedSpaceMigrationResult> RelocateAsync(
        ManagedSpaceMigrationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        lifetime.EnsureActive();
        if (inspectBeginEligibility is not null)
        {
            ManagedSpaceRelocationBeginEligibility eligibility;
            try
            {
                eligibility =
                    await inspectBeginEligibility(lifetime.Token);
                lifetime.EnsureActive();
            }
            catch (ManagedSpaceMigrationServiceException)
            {
                throw;
            }
            catch (Exception error)
            {
                throw ManagedSpaceMigrationErrorCode
                    .BeginProbeFailure(error);
            }
            if (eligibility
                != ManagedSpaceRelocationBeginEligibility.Ready)
            {
                throw ManagedSpaceMigrationErrorCode
                    .BeginPreflightFailure(eligibility);
            }
        }
        if (!await reviewPrompt.ConfirmMaintenanceBeginAsync(
                lifetime.Token))
        {
            throw new ManagedSpaceMigrationPreflightDeclinedException(
                "space.migration.maintenance_begin_declined");
        }
        lifetime.EnsureActive();

        IManagedSpaceMigrationService service = serviceFactory();
        ManagedSpaceMigrationResult result = await service.RelocateAsync(
            request,
            reviewPrompt.ReviewAsync,
            lifetime.Token);
        if (!IsSourceReopenEligible(result))
            return result;

        bool reopen = await reviewPrompt.ConfirmSourceReopenAsync(
            result.Review,
            result.Receipt,
            lifetime.Token);
        if (!reopen)
            return result;

        IRootClaimLease sourceLease = await rootClaims.AcquireAsync(
            new RootClaimRequest(
                sourceContext,
                RootClaimOperation.OpenExistingSpace,
                RootWriterBoundary.CooperatingManagedWritersOnly,
                []),
            lifetime.Token);
        if (!ManagedSpaceLaunchResolver.SameTarget(
                sourceLease.Context,
                sourceContext))
        {
            await sourceLease.DisposeAsync();
            throw new InvalidOperationException(
                "space.migration.source_reopen_context_mismatch");
        }

        await activateSourceHost(sourceLease, lifetime.Token);
        return result;
    }

    private bool IsSourceReopenEligible(
        ManagedSpaceMigrationResult result)
    {
        ManagedSpaceMigrationReview review = result.Review;
        ManagedSpaceMigrationReceipt receipt = result.Receipt;
        return result.Outcome == ManagedSpaceMigrationOutcome.Declined
            && receipt.Ownership == ManagedSpaceMaintenanceOwnership.Old
            && receipt.SourceHostClosed == true
            && receipt.MaintenanceReleased == true
            && receipt.JournalFinalized == true
            && review.MigrationId != Guid.Empty
            && receipt.MigrationId == review.MigrationId
            && review.SpaceId == sourceContext.SpaceId
            && receipt.SpaceId == sourceContext.SpaceId
            && Equals(
                review.SourceRoot.Identity,
                sourceContext.DataRoot.Identity)
            && StringComparer.Ordinal.Equals(
                review.SourceRoot.CanonicalPath,
                sourceContext.DataRoot.CanonicalPath)
            && StringComparer.OrdinalIgnoreCase.Equals(
                review.SourceDescriptorSha256,
                sourceContext.DescriptorSha256);
    }
}

public sealed class UnavailableManagedSpaceMigrationService
    : IManagedSpaceMigrationService,
      IDesktopManagedSpaceMigrationController
{
    public Task<ManagedSpaceMigrationResult> RelocateAsync(
        ManagedSpaceMigrationRequest request,
        Func<ManagedSpaceMigrationReview, CancellationToken, Task<ManagedSpaceMigrationDecision>>
            confirmReviewAsync,
        CancellationToken cancellationToken)
    {
        _ = request;
        _ = confirmReviewAsync;
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException(
            "space.migration.unavailable");
    }

    public Task<ManagedSpaceMigrationResult> RelocateAsync(
        ManagedSpaceMigrationRequest request,
        CancellationToken cancellationToken)
    {
        _ = request;
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException(
            "space.migration.unavailable");
    }
}

public sealed class UnavailableManagedSpaceMigrationReviewPrompt
    : IManagedSpaceMigrationReviewPrompt
{
    public Task<bool> ConfirmMaintenanceBeginAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException(
            "space.migration.maintenance_begin_unavailable");
    }

    public Task<ManagedSpaceMigrationDecision> ReviewAsync(
        ManagedSpaceMigrationReview review,
        CancellationToken cancellationToken)
    {
        _ = review;
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException(
            "space.migration.review_unavailable");
    }

    public Task<bool> ConfirmSourceReopenAsync(
        ManagedSpaceMigrationReview review,
        ManagedSpaceMigrationReceipt receipt,
        CancellationToken cancellationToken)
    {
        _ = review;
        _ = receipt;
        cancellationToken.ThrowIfCancellationRequested();
        throw new InvalidOperationException(
            "space.migration.source_reopen_unavailable");
    }
}
