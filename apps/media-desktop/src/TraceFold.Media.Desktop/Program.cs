using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Diagnostics;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Preferences;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Infrastructure.Paths;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        OwnedLegacyTestProvisioningOptionResult ownedLegacyProvisioning =
            OwnedLegacyTestProvisioningOptionParser.Parse(args);
        if (ownedLegacyProvisioning.Requested)
        {
            return OwnedLegacyTestProvisionerRunner.Run(
                ownedLegacyProvisioning);
        }

        if (PackageProbeOptions.IsRequested(args))
        {
            PackageProbeOptionResult probe = PackageProbeOptions.Parse(args);
            if (probe.State != PackageProbeOptionState.Ready)
            {
                return 2;
            }

            return PackageProbeRunner.RunAsync(probe.Request!)
                .GetAwaiter()
                .GetResult();
        }

        DesktopLaunchOptionResult launch = DesktopLaunchOptionParser.Parse(args);
        if (launch.State != DesktopLaunchOptionState.Ready
            || launch.Options is not DesktopLaunchOptions options)
        {
            return 2;
        }

        ShellApplicationIdentity.ApplyAndReport();

        var lifecycleOutcome = new DesktopLifecycleOutcome();
        string? token = Environment.GetEnvironmentVariable(
            OwnedValidationMarkerCodec.TokenEnvironmentVariable);
        DesktopOwnedValidationLaunch? ownedValidationLaunch = null;
        try
        {
            DesktopLaunchOptions routeOptions = options;
            if (routeOptions.IsOwnedValidationRequest)
            {
                if (string.IsNullOrWhiteSpace(token))
                {
                    lifecycleOutcome.RecordFailure(
                        DesktopLifecyclePhases.OwnedValidation,
                        "desktop.owned_validation_token_missing");
                    lifecycleOutcome.MarkTerminal();
                    DesktopLifecycleDiagnostics.Present(
                        lifecycleOutcome.Capture());
                    return 2;
                }

                try
                {
                    OwnedValidationMarker marker =
                        OwnedValidationMarkerCodec.DecodeAndVerify(
                            routeOptions.OwnedValidationMarker!,
                            token);
                    OwnedValidationLaunchEnvironment environment =
                        marker.Mode == OwnedValidationLaunchMode.Managed
                            ? OwnedValidationSpaceServicesFactory
                                .CreateExplicitForRecoveryAsync(
                                    routeOptions.OwnedValidationMarker!,
                                    token,
                                    CancellationToken.None)
                                .AsTask()
                                .GetAwaiter()
                                .GetResult()
                            : OwnedValidationSpaceServicesFactory
                                .CreateExplicitAsync(
                                    routeOptions.OwnedValidationMarker!,
                                    token,
                                    CancellationToken.None)
                                .AsTask()
                                .GetAwaiter()
                                .GetResult();
                    ownedValidationLaunch =
                        new DesktopOwnedValidationLaunch(
                            environment,
                            token,
                            environment.Mode
                                == OwnedValidationLaunchMode.Managed
                                ? new OwnedValidationSettingsWriteObserver()
                                : null);
                    SpaceId? managedSpaceId =
                        ownedValidationLaunch.Mode
                            == OwnedValidationLaunchMode.Managed
                            ? ownedValidationLaunch.ManagedSpaceId
                            : null;
                    if (ownedValidationLaunch.Mode
                            == OwnedValidationLaunchMode.Managed
                        && managedSpaceId is null)
                    {
                        throw new SpaceClaimException(
                            "space.owned_validation_child_id_required");
                    }
                    if (ownedValidationLaunch.Mode
                            == OwnedValidationLaunchMode.Managed
                        && !ownedValidationLaunch.IsRecoveryBootstrap)
                    {
                        throw new SpaceClaimException(
                            "space.owned_validation_recovery_bootstrap_required");
                    }
                    if (ownedValidationLaunch.Mode
                            == OwnedValidationLaunchMode.Legacy
                        && string.IsNullOrWhiteSpace(
                            ownedValidationLaunch.LegacyDataRoot))
                    {
                        throw new SpaceClaimException(
                            "space.owned_validation_legacy_root_missing");
                    }
                    routeOptions = routeOptions.BindOwnedValidation(
                        ownedValidationLaunch.ScopeId,
                        managedSpaceId);
                    token = null;
                }
                catch (Exception exception)
                {
                    lifecycleOutcome.RecordFailure(
                        DesktopLifecyclePhases.OwnedValidation,
                        exception,
                        "desktop.owned_validation_failed");
                    lifecycleOutcome.MarkTerminal();
                    DesktopLifecycleDiagnostics.Present(
                        lifecycleOutcome.Capture());
                    return 1;
                }
            }
            else if (token is not null)
            {
                lifecycleOutcome.RecordFailure(
                    DesktopLifecyclePhases.OwnedValidation,
                    "desktop.owned_validation_marker_missing");
                lifecycleOutcome.MarkTerminal();
                DesktopLifecycleDiagnostics.Present(
                    lifecycleOutcome.Capture());
                return 2;
            }

            return RunReady(
                routeOptions,
                ownedValidationLaunch,
                lifecycleOutcome);
        }
        finally
        {
            DisposeOwnedValidation(
                ownedValidationLaunch,
                lifecycleOutcome);
        }
    }

    private static int RunReady(
        DesktopLaunchOptions options,
        DesktopOwnedValidationLaunch? ownedValidationLaunch,
        DesktopLifecycleOutcome lifecycleOutcome)
    {
        JsonRootClaimCoordinator? spaceCoordinator =
            ownedValidationLaunch?.Coordinator;
        if (spaceCoordinator is null && ownedValidationLaunch is null)
        {
            spaceCoordinator =
                CurrentUserSpaceServicesFactory.CreateProduction();
        }
        AppDataPaths recoveryPaths;
        if (ownedValidationLaunch is
            {
                Mode: OwnedValidationLaunchMode.Managed,
                IsRecoveryBootstrap: true
            } ownedRecovery)
        {
            recoveryPaths = ownedRecovery.RecoveryBootstrapPaths;
        }
        else if (ownedValidationLaunch
            is { LegacyDataRoot: string ownedLegacyRoot })
        {
            recoveryPaths = new LocalAppDataPathProvider(
                ownedLegacyRoot).GetPaths();
        }
        else
        {
            recoveryPaths =
                new LocalAppDataPathProvider().GetPaths();
        }

        IReadOnlyList<ManagedSpaceRelocationRecoverySummary>?
            recoveryCandidates = null;
        if (ownedValidationLaunch is null
            || ownedValidationLaunch.Mode
                == OwnedValidationLaunchMode.Managed)
        {
            try
            {
                recoveryCandidates =
                    DesktopManagedSpaceMigrationRecoveryDiscovery
                        .ListAsync(
                            recoveryPaths,
                            spaceCoordinator!,
                            ownedValidationLaunch?.IdentityProbe
                                ?? new Win32RootIdentityResolver(),
                            options.ManagedSpaceId,
                            CancellationToken.None)
                        .GetAwaiter()
                        .GetResult();
            }
            catch (Exception exception)
            {
                lifecycleOutcome.RecordFailure(
                    DesktopLifecyclePhases.RecoveryDiscovery,
                    exception,
                    "desktop.recovery_discovery_failed");
                lifecycleOutcome.MarkTerminal();
                DesktopLifecycleDiagnostics.Present(
                    lifecycleOutcome.Capture());
                return 1;
            }
        }
        bool recoveryStartup =
            recoveryCandidates is { Count: > 0 };
        SpaceContext? resolvedManagedContext = null;
        if (options.IsManaged && !recoveryStartup)
        {
            try
            {
                if (ownedValidationLaunch is null)
                {
                    resolvedManagedContext =
                        ManagedSpaceLaunchResolver.ResolveAsync(
                            options,
                            spaceCoordinator
                                ?? throw new DesktopLaunchContractException(
                                    "desktop.managed_space_coordinator_missing"),
                            CancellationToken.None)
                        .GetAwaiter()
                        .GetResult();
                }
                else
                {
                    SpaceId managedSpaceId =
                        ownedValidationLaunch.ManagedSpaceId
                        ?? throw new SpaceClaimException(
                            "space.owned_validation_managed_id_missing");
                    resolvedManagedContext =
                        ownedValidationLaunch.Coordinator
                            .ResolveRegisteredReadyAsync(
                                managedSpaceId,
                                CancellationToken.None)
                            .AsTask()
                            .GetAwaiter()
                            .GetResult();
                    if (!ManagedSpaceLaunchResolver.SameTarget(
                            resolvedManagedContext,
                            managedSpaceId))
                    {
                        throw new SpaceClaimException(
                            "space.owned_validation_managed_context_mismatch");
                    }
                    ownedValidationLaunch.BindVerifiedManagedContext(
                        resolvedManagedContext);
                }
            }
            catch (Exception exception)
            {
                lifecycleOutcome.RecordFailure(
                    ownedValidationLaunch is null
                        ? DesktopLifecyclePhases.ManagedRouting
                        : DesktopLifecyclePhases.OwnedValidation,
                    exception,
                    ownedValidationLaunch is null
                        ? "desktop.managed_routing_failed"
                        : "desktop.owned_validation_managed_routing_failed");
                DisposeOwnedValidation(
                    ownedValidationLaunch,
                    lifecycleOutcome);
                lifecycleOutcome.MarkTerminal();
                DesktopLifecycleDiagnostics.Present(
                    lifecycleOutcome.Capture());
                return 1;
            }
        }

        AppInstance current;
        AppActivationArguments activationArguments;
        AppInstance primary;
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            current = AppInstance.GetCurrent();
            activationArguments = current.GetActivatedEventArgs();
            primary = AppInstance.FindOrRegisterForKey(
                recoveryStartup
                    ? ownedValidationLaunch
                        is {
                            Mode: OwnedValidationLaunchMode.Managed
                        } ownedInstanceRecovery
                        ? DesktopInstanceKeyPolicy.ForOwnedRecovery(
                            options,
                            ownedInstanceRecovery.ScopeId,
                            ownedInstanceRecovery.NamespaceName)
                        : DesktopInstanceKeyPolicy.RecoveryKey
                    : DesktopInstanceKeyPolicy.For(options));
        }
        catch (Exception exception)
        {
            lifecycleOutcome.RecordFailure(
                DesktopLifecyclePhases.InstanceRouting,
                exception,
                "desktop.instance_routing_failed");
            DisposeOwnedValidation(
                ownedValidationLaunch,
                lifecycleOutcome);
            lifecycleOutcome.MarkTerminal();
            DesktopLifecycleDiagnostics.Present(
                lifecycleOutcome.Capture());
            return 1;
        }

        if (!primary.IsCurrent)
        {
            int redirectExitCode = SingleInstanceCoordinator.RedirectToPrimary(
                primary,
                activationArguments);
            if (redirectExitCode != 0)
            {
                lifecycleOutcome.RecordFailure(
                    DesktopLifecyclePhases.InstanceRouting,
                    "desktop.activation_redirect_failed");
            }

            DisposeOwnedValidation(
                ownedValidationLaunch,
                lifecycleOutcome);
            lifecycleOutcome.MarkTerminal();
            DesktopLifecycleSnapshot redirectLifecycle =
                lifecycleOutcome.Capture();
            DesktopLifecycleDiagnostics.Present(redirectLifecycle);
            return redirectExitCode != 0
                ? redirectExitCode
                : redirectLifecycle.ExitCode;
        }

        ManagedSpaceLaunchSession? managedLaunch = null;
        ILegacyStartupSession? legacyStartupSession = null;
        UiPreferencesStartupState uiPreferences;
        string admissionPhase = options.IsManaged
            ? DesktopLifecyclePhases.ManagedAdmission
            : DesktopLifecyclePhases.LegacyAdmission;
        try
        {
            if (recoveryStartup)
            {
                admissionPhase = DesktopLifecyclePhases.Preferences;
                uiPreferences = ownedValidationLaunch
                    is { IsRecoveryBootstrap: true }
                        ? UiPreferencesStartup.LoadInMemory(
                            recoveryPaths)
                        : UiPreferencesStartup.Load(recoveryPaths);
            }
            else if (options.IsManaged)
            {
                managedLaunch = ManagedSpaceLaunchSession
                    .AcquireResolvedPrimaryAsync(
                        options,
                        resolvedManagedContext!,
                        spaceCoordinator!,
                        CancellationToken.None)
                    .GetAwaiter()
                    .GetResult();
                admissionPhase = DesktopLifecyclePhases.Preferences;
                uiPreferences = UiPreferencesStartup.Load(
                    managedLaunch.Paths);
            }
            else
            {
                if (spaceCoordinator is null)
                {
                    if (ownedValidationLaunch is not null)
                    {
                        throw new DesktopLaunchContractException(
                            "w1.owned_validation_coordinator_missing");
                    }
                    spaceCoordinator =
                        CurrentUserSpaceServicesFactory.CreateProduction();
                }
                AppDataPaths requestedLegacyPaths =
                    ownedValidationLaunch is
                        { LegacyDataRoot: string validationLegacyRoot }
                        ? new LocalAppDataPathProvider(
                            validationLegacyRoot).GetPaths()
                        : new LocalAppDataPathProvider().GetPaths();
                legacyStartupSession = spaceCoordinator
                    .BeginLegacyStartupAsync(
                        requestedLegacyPaths.RootDirectory,
                        CancellationToken.None)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
                AppDataPaths legacyPaths =
                    LegacyStartupPathContract.RequireAdmittedStartupPaths(
                        legacyStartupSession);
                admissionPhase = DesktopLifecyclePhases.Preferences;
                uiPreferences = UiPreferencesStartup.Load(legacyPaths);
            }
        }
        catch (Exception exception)
        {
            lifecycleOutcome.RecordFailure(
                admissionPhase,
                exception,
                admissionPhase switch
                {
                    DesktopLifecyclePhases.ManagedAdmission =>
                        "desktop.managed_admission_failed",
                    DesktopLifecyclePhases.LegacyAdmission =>
                        "desktop.legacy_admission_failed",
                    _ => "desktop.preferences_failed"
                });
            ReleaseBeforeAppStart(
                managedLaunch,
                legacyStartupSession,
                lifecycleOutcome);
            DisposeOwnedValidation(
                ownedValidationLaunch,
                lifecycleOutcome);
            lifecycleOutcome.MarkTerminal();
            DesktopLifecycleDiagnostics.Present(
                lifecycleOutcome.Capture());
            return 1;
        }

        bool appOwnsLaunchAdmissions = false;
        try
        {
            Microsoft.UI.Xaml.Application.Start(initializationParameters =>
            {
                var context = new DispatcherQueueSynchronizationContext(
                    DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                _ = initializationParameters;
                var app = new App(
                    primary,
                    uiPreferences,
                    spaceCoordinator,
                    managedLaunch,
                    legacyStartupSession,
                    lifecycleOutcome,
                    ownedValidationLaunch,
                    recoveryStartup ? recoveryCandidates : null);
                appOwnsLaunchAdmissions = true;
                GC.KeepAlive(app);
            });
        }
        catch (Exception exception)
        {
            lifecycleOutcome.RecordFailure(
                DesktopLifecyclePhases.AppStart,
                exception,
                "desktop.app_start_failed");
        }
        finally
        {
            if (!appOwnsLaunchAdmissions)
            {
                ReleaseBeforeAppStart(
                    managedLaunch,
                    legacyStartupSession,
                    lifecycleOutcome);
            }
        }

        DisposeOwnedValidation(
            ownedValidationLaunch,
            lifecycleOutcome);
        DesktopLifecycleSnapshot lifecycle = lifecycleOutcome.Capture();
        if (!lifecycle.IsTerminal)
        {
            lifecycleOutcome.RecordFailure(
                DesktopLifecyclePhases.AppStart,
                "desktop.lifecycle_unconfirmed");
        }

        lifecycleOutcome.MarkTerminal();
        lifecycle = lifecycleOutcome.Capture();
        DesktopLifecycleDiagnostics.Present(lifecycle);
        return lifecycle.ExitCode;
    }

    private static void ReleaseBeforeAppStart(
        ManagedSpaceLaunchSession? managedLaunch,
        ILegacyStartupSession? legacyStartupSession,
        DesktopLifecycleOutcome outcome)
    {
        if (managedLaunch is not null)
        {
            try
            {
                managedLaunch.DisposeAsync()
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
            }
            catch (Exception exception)
            {
                outcome.RecordFailure(
                    DesktopLifecyclePhases.ManagedRelease,
                    exception,
                    "desktop.managed_release_failed",
                    cleanup: true);
            }
        }

        if (legacyStartupSession is not null)
        {
            try
            {
                legacyStartupSession.DisposeAsync()
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
            }
            catch (Exception exception)
            {
                outcome.RecordFailure(
                    DesktopLifecyclePhases.LegacyRelease,
                    exception,
                    "desktop.legacy_release_failed",
                    cleanup: true);
            }
        }
    }

    private static void DisposeOwnedValidation(
        DesktopOwnedValidationLaunch? ownedValidationLaunch,
        DesktopLifecycleOutcome outcome)
    {
        if (ownedValidationLaunch is null)
        {
            return;
        }

        try
        {
            ownedValidationLaunch.Dispose();
        }
        catch (Exception exception)
        {
            outcome.RecordFailure(
                DesktopLifecyclePhases.OwnedValidation,
                exception,
                "desktop.owned_validation_release_failed",
                cleanup: true);
        }
    }
}
