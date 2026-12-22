using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Serilog;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Composition;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Interop;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Preferences;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Desktop;

public sealed partial class App : Microsoft.UI.Xaml.Application
{
    private enum ShutdownReceiptStage
    {
        Closing,
        ExitBegin,
        Deferred,
        Coordinator,
        TerminalReady
    }

    private enum ShutdownReceiptStatus
    {
        Observed,
        Started,
        Duplicate,
        Deferred,
        Ready
    }

    private enum ShutdownDeferReason
    {
        ManagedMigrationRunning,
        UnconfirmedHostClose,
        AlreadyStarted,
        UnconfirmedShutdown
    }

    private readonly AppInstance _primaryInstance;
    private AppDataPaths _paths;
    private UiPreferencesRuntime _uiPreferences;
    private readonly JsonRootClaimCoordinator? _spaceCoordinator;
    private ManagedSpaceLaunchSession? _managedSpaceLaunch;
    private readonly ILegacyStartupSession? _legacyStartupSession;
    private readonly DesktopOwnedValidationLaunch? _ownedValidationLaunch;
    private readonly IReadOnlyList<
        ManagedSpaceRelocationRecoverySummary>? _recoveryCandidates;
    private readonly DesktopLifecycleOutcome _lifecycleOutcome;
    private readonly object _shutdownSync = new();
    private readonly AudioStartupAdmission _audioStartupAdmission = new();
    private IHost? _host;
    private WindowContext? _windowContext;
    private AppShutdownCoordinator? _shutdownCoordinator;
    private DesktopManagedSpaceMigrationRoot? _migrationRoot;
    private readonly List<DesktopManagedSpaceMigrationRoot>
        _migrationRoots = [];
    private DesktopManagedSpaceMigrationRecoveryRoot? _recoveryRoot;
    private IManagedSpaceMigrationReviewPrompt? _migrationReviewPrompt;
    private IHost? _pendingMigrationTargetHost;
    private MainWindow? _pendingMigrationTargetWindow;
    private DesktopManagedSpaceMigrationRoot?
        _pendingMigrationTargetRoot;
    private ManagedSpaceLaunchSession?
        _pendingMigrationTargetSession;
    private AppShutdownCoordinator?
        _pendingMigrationTargetShutdown;
    private IHost? _pendingSourceHostToClose;
    private MainWindow? _pendingSourceWindowToClose;
    private Task<bool>? _shutdownTask;
    private int _exitStarted;
    private int _windowCloseAfterShutdown;
    private long _activationObservationOrdinal;
    private ActivationObservedWindow? _activationObservedWindow;

    public App()
        : this(AppInstance.GetCurrent())
    {
    }

    public App(AppInstance primaryInstance)
        : this(
            primaryInstance,
            UiPreferencesStartup.Load(),
            spaceCoordinator: null,
            managedSpaceLaunch: null,
            legacyStartupSession: null,
            ownedValidationLaunch: null,
            lifecycleOutcome: new DesktopLifecycleOutcome())
    {
    }

    public App(
        AppInstance primaryInstance,
        UiPreferencesStartupState startup)
        : this(
            primaryInstance,
            startup,
            spaceCoordinator: null,
            managedSpaceLaunch: null,
            legacyStartupSession: null,
            ownedValidationLaunch: null,
            lifecycleOutcome: new DesktopLifecycleOutcome())
    {
    }

    public App(
        AppInstance primaryInstance,
        UiPreferencesStartupState startup,
        JsonRootClaimCoordinator? spaceCoordinator,
        ManagedSpaceLaunchSession? managedSpaceLaunch,
        ILegacyStartupSession? legacyStartupSession,
        DesktopLifecycleOutcome lifecycleOutcome,
        DesktopOwnedValidationLaunch? ownedValidationLaunch = null,
        IReadOnlyList<ManagedSpaceRelocationRecoverySummary>?
            recoveryCandidates = null)
    {
        ArgumentNullException.ThrowIfNull(primaryInstance);
        ArgumentNullException.ThrowIfNull(startup);
        if (managedSpaceLaunch is not null
            && managedSpaceLaunch.Paths != startup.Paths)
        {
            throw new DesktopLaunchContractException(
                "w1.launch_paths_mismatch");
        }
        if (managedSpaceLaunch is not null && legacyStartupSession is not null)
        {
            throw new DesktopLaunchContractException(
                "w1.launch_admission_owner_conflict");
        }
        if (legacyStartupSession is not null)
        {
            LegacyStartupPathContract.RequireBoundStartupPaths(
                legacyStartupSession,
                startup.Paths);
        }
        if ((managedSpaceLaunch is not null || legacyStartupSession is not null)
            && spaceCoordinator is null)
        {
            throw new DesktopLaunchContractException(
                "w1.launch_coordinator_required");
        }
        SpaceId? ownedRecoverySpaceId = null;
        if (ownedValidationLaunch is
            {
                Mode: OwnedValidationLaunchMode.Managed,
                IsRecoveryBootstrap: true
            } ownedRecovery
            && ReferenceEquals(
                ownedRecovery.Coordinator,
                spaceCoordinator)
            && ownedRecovery.ManagedSpaceId is SpaceId ownedSpaceId
            && ownedRecovery.RecoveryBootstrapPaths
                == startup.Paths)
        {
            ownedRecoverySpaceId = ownedSpaceId;
        }
        bool isOwnedRecoveryBootstrap =
            ownedRecoverySpaceId is not null;
        if (recoveryCandidates is not null
            && (recoveryCandidates.Count == 0
                || recoveryCandidates.Any(candidate =>
                    candidate is null)
                || managedSpaceLaunch is not null
                || legacyStartupSession is not null
                || spaceCoordinator is null
                || (ownedValidationLaunch is not null
                    && !isOwnedRecoveryBootstrap)
                || (isOwnedRecoveryBootstrap
                    && recoveryCandidates.Any(candidate =>
                        candidate.SpaceId
                            != ownedRecoverySpaceId))))
        {
            throw new DesktopLaunchContractException(
                "w1.recovery_bootstrap_contract_invalid");
        }

        _primaryInstance = primaryInstance;
        _paths = startup.Paths;
        _uiPreferences = startup.Runtime;
        _spaceCoordinator = spaceCoordinator;
        _managedSpaceLaunch = managedSpaceLaunch;
        _legacyStartupSession = legacyStartupSession;
        _ownedValidationLaunch = ownedValidationLaunch;
        _recoveryCandidates = recoveryCandidates is null
            ? null
            : Array.AsReadOnly(recoveryCandidates.ToArray());
        _lifecycleOutcome = lifecycleOutcome
            ?? throw new ArgumentNullException(nameof(lifecycleOutcome));
        InitializeComponent();
        DispatcherShutdownMode =
            DispatcherShutdownMode.OnExplicitShutdown;
        _primaryInstance.Activated += OnActivated;
        UnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            DispatcherQueue appDispatcher =
                DispatcherQueue.GetForCurrentThread()
                ?? throw new InvalidOperationException(
                    "The App-root dispatcher is unavailable.");
            if (_spaceCoordinator is not null)
            {
                _migrationReviewPrompt =
                    new WindowsManagedSpaceMigrationReviewPrompt(
                        appDispatcher,
                        new MrtUiStringProvider());
            }
            if (_recoveryCandidates is not null)
            {
                await RunRecoveryStartupAsync(appDispatcher);
                return;
            }
            DesktopLaunchMaintenanceRelease? migrationLaunchRelease = null;
            if (_managedSpaceLaunch is not null)
            {
                var migrationLifetime =
                    new DesktopManagedSpaceMaintenanceLifetime();
                migrationLaunchRelease = new();
                IManagedSpaceMigrationReviewPrompt migrationReviewPrompt =
                    _migrationReviewPrompt
                    ?? throw new InvalidOperationException(
                        "Desktop managed migration prompt is unavailable.");
                _migrationRoot = new DesktopManagedSpaceMigrationRoot(
                    _paths,
                    _managedSpaceLaunch.Lease,
                    _spaceCoordinator!,
                    migrationLifetime,
                    migrationReviewPrompt,
                    ActivateRecoveredSourceHostAsync,
                    migrationLaunchRelease.ReleaseAsync);
                _migrationRoots.Add(_migrationRoot);
            }
            else if (_spaceCoordinator is not null
                && _ownedValidationLaunch is null)
            {
                _recoveryRoot = CreateRecoveryRoot(appDispatcher);
            }

            _host = _managedSpaceLaunch is not null
                ? DesktopCompositionRoot.BuildManagedHost(
                    _paths,
                    _managedSpaceLaunch.Lease,
                    _spaceCoordinator!,
                    _uiPreferences,
                    _ownedValidationLaunch,
                    _migrationRoot,
                    _migrationReviewPrompt,
                    migrationRecoveryController: null)
                : _legacyStartupSession is not null
                    ? DesktopCompositionRoot.BuildHost(
                        _paths,
                        _spaceCoordinator!,
                        _legacyStartupSession,
                        _uiPreferences,
                        _ownedValidationLaunch,
                        migrationRecoveryController: _recoveryRoot)
                    : DesktopCompositionRoot.BuildHost(
                        _paths,
                        _uiPreferences,
                        _recoveryRoot);
            _shutdownCoordinator = CreateShutdownCoordinator(_host);
            migrationLaunchRelease?.Attach(_shutdownCoordinator);
            if (_managedSpaceLaunch is not null)
            {
                await _host.Services
                    .GetRequiredService<IDirectorySettingsStore>()
                    .LoadAsync(CancellationToken.None);
            }

            await _host.StartAsync();
            _host.Services
                .GetRequiredService<ReadOnlyIpcAccessService>()
                .MarkHostReady();
            // Register the real audio producer without opening a source or
            // creating a playback session. The Host singleton remains the
            // owner through shutdown and drains before the root lease.
            _ = _host.Services.GetRequiredService<
                IAudioSourceAccessFactory>();

            if (_migrationRoot is not null
                && _managedSpaceLaunch is not null)
            {
                IRootClaimLease sourceLease =
                    _managedSpaceLaunch.Lease;
                _migrationRoot.AttachHostOperations(
                    new DesktopManagedSpaceMigrationHostOperations(
                        _managedSpaceLaunch,
                        SealSourceForMigrationAsync,
                        cancellationToken => _shutdownCoordinator!
                            .DrainSourceForMaintenanceAsync(
                                sourceLease.Reference,
                                cancellationToken),
                        CloseSourceHostForMigrationAsync,
                        ActivateTargetHostAsync,
                        CloseUnconfirmedTargetHostAsync));
            }

            MainWindow window = _host.Services.GetRequiredService<MainWindow>();
            _windowContext = _host.Services.GetRequiredService<WindowContext>();
            _windowContext.SetMainWindow(window);
            window.AppWindow.Closing += OnMainWindowClosing;
            window.Activate();
            TryObserveActivation("WindowReady", 0, true, uiWindow: window);

            await AudioStartupInitialization.InitializeWhenReadyAsync(
                _host.Services.GetRequiredService<IStartupCoordinator>(),
                _audioStartupAdmission,
                cancellationToken => _host.Services
                    .GetRequiredService<AudioPlayerViewModel>()
                    .InitializeAsync(cancellationToken),
                CancellationToken.None);
            await _host.Services
                .GetRequiredService<AudioTransportController>()
                .StartAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            _lifecycleOutcome.RecordFailure(
                DesktopLifecyclePhases.AppLaunch,
                exception,
                "desktop.launch_failed");
            Log.Fatal(
                exception,
                "DesktopLaunchFailed ErrorCode={ErrorCode}",
                DesktopLifecycleExceptionCodes.For(
                    exception,
                    "desktop.launch_failed"));
            await ShutdownAndExitAsync();
        }
    }

    private async Task RunRecoveryStartupAsync(
        DispatcherQueue appDispatcher)
    {
        IReadOnlyList<ManagedSpaceRelocationRecoverySummary>
            candidates = _recoveryCandidates
            ?? throw new InvalidOperationException(
                "Desktop recovery startup candidates are unavailable.");
        _recoveryRoot = CreateRecoveryRoot(appDispatcher);
        var prompt =
            new WindowsManagedSpaceMigrationRecoverySelectionPrompt(
                appDispatcher,
                new MrtUiStringProvider());
        ManagedSpaceRelocationRecoverySummary? selected =
            await prompt.SelectAsync(
                candidates,
                CancellationToken.None);
        if (selected is null)
        {
            await ShutdownAndExitAsync();
            return;
        }

        await _recoveryRoot.RecoverAsync(
            new ManagedSpaceMigrationRecoveryRequest(
                selected.MigrationId,
                selected.SelectedMaintenanceEpoch,
                selected.RegistryRawSha256),
            CancellationToken.None);
        if (_host is null)
        {
            throw new InvalidOperationException(
                "Desktop recovery did not activate a Host.");
        }
    }

    private DesktopManagedSpaceMigrationRecoveryRoot CreateRecoveryRoot(
        DispatcherQueue appDispatcher) =>
        new DesktopManagedSpaceMigrationRecoveryRoot(
            _paths,
            _spaceCoordinator
                ?? throw new InvalidOperationException(
                    "Desktop recovery coordinator is unavailable."),
            _ownedValidationLaunch?.IdentityProbe
                ?? new Win32RootIdentityResolver(),
            new DesktopManagedSpaceMaintenanceLifetime(),
            new WindowsManagedSpaceMigrationRecoveryReviewPrompt(
                appDispatcher,
                new MrtUiStringProvider()),
            ActivateRecoverySourceHostAsync,
            ActivateRecoveryTargetHostAsync,
            CloseUnconfirmedRecoveredHostAsync);

    private AppShutdownCoordinator CreateShutdownCoordinator(IHost host)
    {
        return new AppShutdownCoordinator(
            host.Services.GetRequiredService<IMetadataEditorRegistry>(),
            host.Services.GetRequiredService<IMediaOperationCoordinator>(),
            host.Services.GetRequiredService<IUiWriteGate>(),
            host.Services.GetRequiredService<IComicReaderShutdown>(),
            new DesktopHostStopper(host),
            host.Services.GetRequiredService<
                ILogger<AppShutdownCoordinator>>(),
            audioSessions: host.Services.GetService<AudioSessionHub>()
                is AudioSessionHub audioHub
                    ? new AudioSessionHubShutdown(audioHub)
                    : null,
            audioTransport:
                host.Services.GetService<IAudioTransportShutdown>(),
            activityPage: host.Services.GetRequiredService<
                ActivityPageViewModel>(),
            storageUsagePage: host.Services.GetRequiredService<
                StorageUsageViewModel>(),
            mediaDrainObserver: host.Services.GetRequiredService<
                IMediaOperationDrainObserver>(),
            thumbnailPresentations:
            [
                host.Services.GetRequiredService<InboxViewModel>(),
                host.Services.GetRequiredService<LibraryViewModel>()
            ],
            readOnlyIpc: host.Services.GetRequiredService<
                IReadOnlyIpcShutdown>(),
            softwareLaunchAdmission: host.Services.GetRequiredService<
                ISoftwareLaunchAdmissionGate>(),
            softwareLaunchService: host.Services.GetService<
                ISoftwareLaunchService>());
    }

    private Task SealSourceForMigrationAsync(
        CancellationToken cancellationToken) =>
        _shutdownCoordinator?.SealSourceAdmissionForMaintenanceAsync(
            cancellationToken)
        ?? Task.FromException(new InvalidOperationException(
            "The desktop shutdown coordinator is unavailable."));

    private async Task CloseSourceHostForMigrationAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IHost? sourceHost = _pendingSourceHostToClose ??= _host;
        MainWindow? sourceWindow =
            _pendingSourceWindowToClose ??= _windowContext?.MainWindow;

        Exception? firstFailure = null;
        if (sourceHost is not null)
        {
            try
            {
                Exception? audioFailure =
                    await CloseAudioOwnershipForRetirementAsync(
                        sourceHost,
                        cancellationToken);
                if (audioFailure is not null)
                {
                    throw new InvalidOperationException(
                        "desktop.migration.audio_transport_drain_incomplete",
                        audioFailure);
                }

                IComicReaderShutdown? readerShutdown =
                    sourceHost.Services.GetService<
                        IComicReaderShutdown>();
                if (readerShutdown is not null
                    && !await readerShutdown.CloseForShutdownAsync(
                        cancellationToken))
                {
                    throw new InvalidOperationException(
                        "desktop.migration.reader_close_incomplete");
                }

                await new DesktopHostStopper(sourceHost).StopAsync(
                    cancellationToken);
            }
            catch (Exception exception)
            {
                firstFailure = exception;
            }
        }

        if (firstFailure is null && sourceWindow is not null)
        {
            sourceWindow.AppWindow.Closing -= OnMainWindowClosing;
            try
            {
                await CloseWindowAndWaitAsync(sourceWindow);
            }
            catch (Exception exception)
            {
                firstFailure ??= exception;
                try
                {
                    sourceWindow.AppWindow.Closing +=
                        OnMainWindowClosing;
                }
                catch
                {
                    // The window is already closed or unavailable.
                }
            }
        }

        if (firstFailure is not null)
        {
            ExceptionDispatchInfo.Capture(firstFailure).Throw();
        }

        _host = null;
        _windowContext = null;
        _shutdownCoordinator = null;
        _pendingSourceHostToClose = null;
        _pendingSourceWindowToClose = null;
        Volatile.Write(ref _windowCloseAfterShutdown, 0);
    }

    private static Exception? SealAudioTransportForHost(IHost host)
    {
        try
        {
            IAudioTransportShutdown transport =
                host.Services.GetRequiredService<IAudioTransportShutdown>();
            transport.SealForShutdown();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private static async Task<Exception?>
        CloseAudioOwnershipForRetirementAsync(
            IHost host,
            CancellationToken cancellationToken)
    {
        Exception? firstFailure = SealAudioTransportForHost(host);
        IAudioTransportShutdown? transport;
        AudioSessionHub? hub;
        try
        {
            transport = host.Services.GetService<IAudioTransportShutdown>();
            hub = host.Services.GetService<AudioSessionHub>();
        }
        catch (Exception exception)
        {
            return firstFailure ?? exception;
        }

        if (transport is not null)
        {
            try
            {
                Exception? failure = await transport
                    .CloseForShutdownAsync(cancellationToken);
                firstFailure ??= failure;
            }
            catch (Exception exception)
            {
                firstFailure ??= exception;
            }
        }
        else
        {
            firstFailure ??= new InvalidOperationException(
                "desktop.migration.audio_transport_unobservable");
        }

        if (hub is not null)
        {
            try
            {
                await hub.DisposeAsync().AsTask().WaitAsync(
                    cancellationToken);
            }
            catch (Exception exception)
            {
                firstFailure ??= exception;
            }
        }
        else
        {
            firstFailure ??= new InvalidOperationException(
                "desktop.migration.audio_hub_unobservable");
        }

        return firstFailure;
    }

    private async Task ActivateTargetHostAsync(
        IRootClaimLease targetLease,
        CancellationToken cancellationToken)
    {
        await ActivateManagedHostAsync(
            targetLease,
            cancellationToken,
            disposeLeaseOnFailure: false,
            observationStage: "MigrationTargetReady",
            deferUnconfirmedHostToCaller: true);
    }

    private Task ActivateRecoveredSourceHostAsync(
        IRootClaimLease sourceLease,
        CancellationToken cancellationToken) =>
        ActivateManagedHostAsync(
            sourceLease,
            cancellationToken,
            disposeLeaseOnFailure: true,
            observationStage: "MigrationSourceHostReopened");

    private async Task ActivateRecoverySourceHostAsync(
        IRootClaimLease sourceLease,
        CancellationToken cancellationToken)
    {
        await ActivateManagedHostAsync(
            sourceLease,
            cancellationToken,
            disposeLeaseOnFailure: false,
            observationStage: "MigrationRecoverySourceReady",
            retireBootstrapHost: true,
            deferUnconfirmedHostToCaller: true);
    }

    private async Task ActivateRecoveryTargetHostAsync(
        IRootClaimLease targetLease,
        CancellationToken cancellationToken)
    {
        await ActivateManagedHostAsync(
            targetLease,
            cancellationToken,
            disposeLeaseOnFailure: false,
            observationStage: "MigrationRecoveryTargetReady",
            retireBootstrapHost: true,
            deferUnconfirmedHostToCaller: true,
            recoveredTargetReadyObserver:
                _ownedValidationLaunch?.RecoveredTargetReadyObserver);
    }

    private Task ActivateManagedHostAsync(
        IRootClaimLease targetLease,
        CancellationToken cancellationToken,
        bool disposeLeaseOnFailure,
        string observationStage,
        bool retireBootstrapHost = false,
        bool deferUnconfirmedHostToCaller = false)
        => ActivateManagedHostAsync(
            targetLease,
            cancellationToken,
            disposeLeaseOnFailure,
            observationStage,
            retireBootstrapHost,
            deferUnconfirmedHostToCaller,
            recoveredTargetReadyObserver: null);

    private async Task ActivateManagedHostAsync(
        IRootClaimLease targetLease,
        CancellationToken cancellationToken,
        bool disposeLeaseOnFailure,
        string observationStage,
        bool retireBootstrapHost,
        bool deferUnconfirmedHostToCaller,
        IRecoveredTargetReadyObserver? recoveredTargetReadyObserver)
    {
        ArgumentNullException.ThrowIfNull(targetLease);
        cancellationToken.ThrowIfCancellationRequested();
        AppDataPaths targetPaths =
            ManagedSpaceLaunchPaths.FromReadyContext(targetLease.Context);
        var targetPreferences = new UiPreferencesRuntime(
            new FileUiPreferencesStore(targetPaths));
        var targetLifetime =
            new DesktopManagedSpaceMaintenanceLifetime();
        var targetLaunchRelease = new DesktopLaunchMaintenanceRelease();
        var targetMigrationRoot = new DesktopManagedSpaceMigrationRoot(
            targetPaths,
            targetLease,
            _spaceCoordinator!,
            targetLifetime,
            _migrationReviewPrompt
            ?? throw new InvalidOperationException(
                "The App-root migration review UI is unavailable."),
            ActivateRecoveredSourceHostAsync,
            targetLaunchRelease.ReleaseAsync);
        _pendingMigrationTargetRoot = targetMigrationRoot;
        MainWindow? targetWindow = null;
        try
        {
            IHost targetHost = DesktopCompositionRoot.BuildManagedHost(
                targetPaths,
                targetLease,
                _spaceCoordinator!,
                targetPreferences,
                _ownedValidationLaunch,
                targetMigrationRoot,
                _migrationReviewPrompt);
            _pendingMigrationTargetHost = targetHost;
            if (!ReferenceEquals(
                    targetHost.Services.GetRequiredService<
                        IRootClaimLease>(),
                    targetLease))
            {
                throw new InvalidOperationException(
                    "desktop.target_host_lease_mismatch");
            }
            AppShutdownCoordinator targetShutdown =
                CreateShutdownCoordinator(targetHost);
            targetLaunchRelease.Attach(targetShutdown);
            _pendingMigrationTargetShutdown = targetShutdown;
            await targetHost.Services
                .GetRequiredService<IDirectorySettingsStore>()
                .LoadAsync(cancellationToken);
            await targetHost.StartAsync(cancellationToken);
            ReadOnlyIpcAccessService targetReadOnlyIpc =
                targetHost.Services.GetRequiredService<
                    ReadOnlyIpcAccessService>();
            _ = targetHost.Services.GetRequiredService<
                IAudioSourceAccessFactory>();
            targetWindow =
                targetHost.Services.GetRequiredService<MainWindow>();
            _pendingMigrationTargetWindow = targetWindow;
            WindowContext targetContext =
                targetHost.Services.GetRequiredService<WindowContext>();
            targetContext.SetMainWindow(targetWindow);
            targetWindow.AppWindow.Closing += OnMainWindowClosing;
            targetWindow.Activate();
            IStartupCoordinator targetStartup =
                targetHost.Services.GetRequiredService<
                    IStartupCoordinator>();
            await AudioStartupInitialization.InitializeWhenReadyAsync(
                targetStartup,
                _audioStartupAdmission,
                cancellationToken => targetHost.Services
                    .GetRequiredService<AudioPlayerViewModel>()
                    .InitializeAsync(cancellationToken),
                CancellationToken.None);
            if (targetStartup.Current.State != StartupState.Ready)
            {
                throw new InvalidOperationException(
                    "desktop.target_host_startup_not_ready");
            }

            try
            {
                ManagedSpaceLaunchSession targetSession =
                    ManagedSpaceLaunchSession.AdoptAcquiredLease(
                        targetLease);
                _pendingMigrationTargetSession = targetSession;
                if (retireBootstrapHost
                    && _managedSpaceLaunch is null
                    && _host is not null)
                {
                    await CloseSourceHostForMigrationAsync(
                        CancellationToken.None);
                }

                if (recoveredTargetReadyObserver is not null)
                {
                    if (_ownedValidationLaunch is not
                        {
                            Mode: OwnedValidationLaunchMode.Managed,
                            ManagedSpaceId: SpaceId ownedSpaceId
                        }
                        ownedValidation
                        || !ReferenceEquals(
                            ownedValidation.Coordinator,
                            _spaceCoordinator)
                        || targetLease.Context.SpaceId != ownedSpaceId)
                    {
                        throw new InvalidOperationException(
                            "desktop.owned_validation_target_ready_scope_mismatch");
                    }

                    SpaceContext registeredTarget =
                        await ownedValidation.Coordinator
                            .ResolveRegisteredReadyAsync(
                                ownedSpaceId,
                                cancellationToken);
                    if (!ManagedSpaceLaunchResolver.SameTarget(
                            targetLease.Context,
                            registeredTarget))
                    {
                        throw new InvalidOperationException(
                            "desktop.owned_validation_target_ready_scope_mismatch");
                    }

                    await recoveredTargetReadyObserver.ObserveAsync(
                        targetHost,
                        targetLease,
                        cancellationToken);
                }

                await targetHost.Services
                    .GetRequiredService<AudioTransportController>()
                    .StartAsync(CancellationToken.None);

                var targetOperations =
                    new DesktopManagedSpaceMigrationHostOperations(
                    targetSession,
                    cancellationToken => targetShutdown
                        .SealSourceAdmissionForMaintenanceAsync(
                            cancellationToken),
                    cancellationToken => targetShutdown
                        .DrainSourceForMaintenanceAsync(
                            targetLease.Reference,
                            cancellationToken),
                    CloseSourceHostForMigrationAsync,
                    ActivateTargetHostAsync,
                    CloseUnconfirmedTargetHostAsync);
                targetMigrationRoot.AttachHostOperations(
                    targetOperations);
                _migrationRoots.Add(targetMigrationRoot);

                _paths = targetPaths;
                _uiPreferences = targetPreferences;
                _host = targetHost;
                _windowContext = targetContext;
                _shutdownCoordinator = targetShutdown;
                _managedSpaceLaunch = targetSession;
                _migrationRoot = targetMigrationRoot;
                _pendingMigrationTargetHost = null;
                _pendingMigrationTargetWindow = null;
                _pendingMigrationTargetRoot = null;
                _pendingMigrationTargetSession = null;
                _pendingMigrationTargetShutdown = null;
                targetReadOnlyIpc.MarkHostReady();
                TryObserveActivation(
                    observationStage,
                    0,
                    true,
                    uiWindow: targetWindow);
            }
            catch (Exception readyFailure)
                when (readyFailure is not
                    ManagedSpaceMigrationHostReadyException)
            {
                throw new ManagedSpaceMigrationHostReadyException(
                    targetLease,
                    readyFailure);
            }
        }
        catch (Exception primaryFailure)
        {
            if (deferUnconfirmedHostToCaller)
                throw;

            Exception? cleanupFailure = null;
            try
            {
                await CloseUnconfirmedTargetHostAsync(
                    CancellationToken.None);
            }
            catch (Exception exception)
            {
                cleanupFailure = exception;
            }
            if (cleanupFailure is null && disposeLeaseOnFailure)
            {
                try
                {
                    await targetLease.DisposeAsync();
                }
                catch (Exception exception)
                {
                    cleanupFailure = exception;
                }
            }

            if (cleanupFailure is not null)
            {
                ExceptionDispatchInfo.Capture(
                    new AggregateException(
                        primaryFailure,
                        cleanupFailure)).Throw();
            }

            ExceptionDispatchInfo.Capture(primaryFailure).Throw();
        }
    }

    private async Task CloseUnconfirmedTargetHostAsync(
        CancellationToken cancellationToken)
    {
        IHost? targetHost = _pendingMigrationTargetHost;
        MainWindow? targetWindow = _pendingMigrationTargetWindow;
        DesktopManagedSpaceMigrationRoot? targetRoot =
            _pendingMigrationTargetRoot;
        ManagedSpaceLaunchSession? targetSession =
            _pendingMigrationTargetSession;
        AppShutdownCoordinator? targetShutdown =
            _pendingMigrationTargetShutdown;
        Exception? firstFailure = null;
        if (targetHost is not null)
        {
            firstFailure = SealAudioTransportForHost(targetHost);
        }
        if (firstFailure is null && targetShutdown is not null)
        {
            try
            {
                if (!await targetShutdown.StopAsync(
                        CancellationToken.None))
                {
                    firstFailure ??= new InvalidOperationException(
                        "desktop.unconfirmed_host_close_incomplete");
                }
                else
                {
                    _pendingMigrationTargetHost = null;
                    _pendingMigrationTargetShutdown = null;
                }
            }
            catch (Exception exception)
            {
                firstFailure ??= exception;
            }
        }
        else if (firstFailure is null && targetHost is not null)
        {
            firstFailure ??= new InvalidOperationException(
                "desktop.unconfirmed_host_join_unobservable");
        }
        if (firstFailure is null && targetWindow is not null)
        {
            try
            {
                targetWindow.AppWindow.Closing -= OnMainWindowClosing;
                await CloseWindowAndWaitAsync(targetWindow);
            }
            catch (Exception exception)
            {
                firstFailure = exception;
            }
        }
        if (firstFailure is null && targetRoot is not null)
        {
            try
            {
                await targetRoot.DisposeAsync();
                _pendingMigrationTargetRoot = null;
            }
            catch (Exception exception)
            {
                firstFailure = exception;
            }
        }
        if (firstFailure is null && targetSession is not null)
        {
            try
            {
                await targetSession.DisposeAsync();
                _pendingMigrationTargetSession = null;
            }
            catch (Exception exception)
            {
                firstFailure = exception;
            }
        }

        if (firstFailure is not null)
            ExceptionDispatchInfo.Capture(firstFailure).Throw();

        _pendingMigrationTargetHost = null;
        _pendingMigrationTargetWindow = null;
        _pendingMigrationTargetRoot = null;
        _pendingMigrationTargetSession = null;
        _pendingMigrationTargetShutdown = null;
    }

    private Task CloseUnconfirmedRecoveredHostAsync(
        ManagedSpaceMaintenanceOwnership ownership,
        CancellationToken cancellationToken)
    {
        _ = ownership;
        return CloseUnconfirmedTargetHostAsync(cancellationToken);
    }

    private static async Task CloseWindowAndWaitAsync(
        MainWindow window)
    {
        var closed = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        void OnClosed(object sender, WindowEventArgs args)
        {
            _ = sender;
            _ = args;
            closed.TrySetResult();
        }

        window.Closed += OnClosed;
        try
        {
            window.Close();
            if (!closed.Task.IsCompleted)
                await closed.Task;
        }
        finally
        {
            window.Closed -= OnClosed;
        }
    }

    private void OnActivated(object? sender, AppActivationArguments args)
    {
        // Receiver-local ordinal only; sender/args do not establish a secondary process identity.
        long activationOrdinal = Interlocked.Increment(ref _activationObservationOrdinal);
        MainWindow? existingWindow = _windowContext?.MainWindow;
        TryObserveActivation("Arrived", activationOrdinal, existingWindow is not null);
        if (existingWindow is null)
        {
            Log.Warning("DesktopActivationArrivedBeforeWindowReady");
            return;
        }

        bool accepted;
        TryObserveActivation("EnqueueBegin", activationOrdinal, true);
        try
        {
            accepted = existingWindow.DispatcherQueue.TryEnqueue(() =>
            {
                // Only this UI delegate may ask a WinUI Window for its fresh HWND.
                TryObserveActivation("UiEntered", activationOrdinal, _windowContext?.MainWindow is not null);
                MainWindow? observedWindow = null;
                try
                {
                    MainWindow window = _windowContext?.MainWindow
                        ?? throw new InvalidOperationException(
                            "Main window is not available.");
                    observedWindow = window;
                    if (window.AppWindow.Presenter is OverlappedPresenter presenter
                        && presenter.State == OverlappedPresenterState.Minimized)
                    {
                        TryObserveActivation("RestoreBegin", activationOrdinal, true, uiWindow: window);
                        presenter.Restore();
                        TryObserveActivation("RestoreReturned", activationOrdinal, true, uiWindow: window);
                    }

                    TryObserveActivation("ActivateBegin", activationOrdinal, true, uiWindow: window);
                    window.Activate();
                    TryObserveActivation("ActivateReturned", activationOrdinal, true, uiWindow: window);
                    TryObserveActivation("UiCompleted", activationOrdinal, true, uiWindow: window);
                }
                catch (Exception exception)
                {
                    TryObserveActivation("UiException", activationOrdinal, observedWindow is not null,
                        operationException: exception, uiWindow: observedWindow);
                    throw;
                }
                finally
                {
                    TryObserveActivation("UiExited", activationOrdinal, observedWindow is not null,
                        uiWindow: observedWindow);
                }
            });
        }
        catch (Exception exception)
        {
            TryObserveActivation("EnqueueException", activationOrdinal, true,
                operationException: exception);
            throw;
        }
        TryObserveActivation("EnqueueReturned", activationOrdinal, true, accepted);
        if (!accepted)
        {
            Log.Warning("DesktopActivationDispatchFailed");
        }
    }

    private sealed record ActivationObservedWindow(long Hwnd, DateTimeOffset CapturedUtc);

    private void TryObserveActivation(
        string stage,
        long activationOrdinal,
        bool windowObjectReady,
        bool? enqueueAccepted = null,
        Exception? operationException = null,
        MainWindow? uiWindow = null)
    {
        try
        {
            DateTimeOffset observationBeginUtc = DateTimeOffset.UtcNow;
            ActivationObservedWindow? primary = Volatile.Read(ref _activationObservedWindow);
            var source = primary is null
                ? ActivationNativeObservation.PrimaryHandleSource.Unknown
                : ActivationNativeObservation.PrimaryHandleSource.CachedUi;
            string? windowReadErrorType = null;
            int? windowReadErrorHResult = null;
            if (uiWindow is not null)
            {
                try
                {
                    long hwnd = WinRT.Interop.WindowNative.GetWindowHandle(uiWindow).ToInt64();
                    primary = hwnd > 0 ? new ActivationObservedWindow(hwnd, DateTimeOffset.UtcNow) : null;
                    source = primary is null
                        ? ActivationNativeObservation.PrimaryHandleSource.Unknown
                        : ActivationNativeObservation.PrimaryHandleSource.FreshUi;
                    Volatile.Write(ref _activationObservedWindow, primary);
                }
                catch (Exception exception)
                {
                    primary = null;
                    source = ActivationNativeObservation.PrimaryHandleSource.Unknown;
                    windowReadErrorType = exception.GetType().FullName;
                    windowReadErrorHResult = exception.HResult;
                }
            }

            var observation = ActivationNativeObservation.Capture(
                primary?.Hwnd, source, primary?.CapturedUtc);
            DateTimeOffset observationEndUtc = DateTimeOffset.UtcNow;
            // No args.Data, sender PID, titles, paths, tokens, or exception objects/messages/stacks.
            // Existing logger may not yet be initialized: absence then remains Unknown, not no event.
            Log.Information(
                "DesktopActivationObservation Stage={Stage} ActivationOrdinal={ActivationOrdinal} " +
                "ObservationBeginUtc={ObservationBeginUtc:o} ObservationEndUtc={ObservationEndUtc:o} " +
                "WindowObjectReady={WindowObjectReady} EnqueueAccepted={EnqueueAccepted} " +
                "Observation={@Observation} WindowReadErrorType={WindowReadErrorType} " +
                "WindowReadErrorHResult={WindowReadErrorHResult} " +
                "OperationExceptionType={OperationExceptionType} OperationExceptionHResult={OperationExceptionHResult}",
                stage, activationOrdinal, observationBeginUtc, observationEndUtc,
                windowObjectReady, enqueueAccepted, observation,
                windowReadErrorType, windowReadErrorHResult,
                operationException?.GetType().FullName, operationException?.HResult);
        }
        catch
        {
            // Observation (including the existing sink) must not change activation or exception flow.
        }
    }

    private void OnMainWindowClosing(
        AppWindow sender,
        AppWindowClosingEventArgs args)
    {
        _ = sender;
        long receiptStarted = Stopwatch.GetTimestamp();
        LogShutdownReceipt(ShutdownReceiptStage.Closing,
            ShutdownReceiptStatus.Observed, receiptStarted);
        if (Volatile.Read(ref _windowCloseAfterShutdown) != 0)
        {
            return;
        }

        args.Cancel = true;
        _ = ShutdownAndExitAsync();
    }

    private async Task ShutdownAndExitAsync()
    {
        long receiptStarted = Stopwatch.GetTimestamp();
        LogShutdownReceipt(ShutdownReceiptStage.ExitBegin,
            ShutdownReceiptStatus.Started, receiptStarted);
        if (_migrationRoots.Any(root => root.IsRunning)
            || _recoveryRoot?.IsRunning == true)
        {
            Log.Warning(
                "DesktopExitDeferredManagedSpaceMigration");
            LogShutdownReceipt(ShutdownReceiptStage.Deferred,
                ShutdownReceiptStatus.Deferred, receiptStarted,
                ShutdownDeferReason.ManagedMigrationRunning);
            return;
        }
        if (_pendingSourceHostToClose is not null
            || _pendingSourceWindowToClose is not null
            || _pendingMigrationTargetHost is not null
            || _pendingMigrationTargetWindow is not null
            || _pendingMigrationTargetSession is not null
            || _pendingMigrationTargetShutdown is not null
            || _pendingMigrationTargetRoot is not null)
        {
            Log.Warning(
                "DesktopExitDeferredUnconfirmedHostClose");
            LogShutdownReceipt(ShutdownReceiptStage.Deferred,
                ShutdownReceiptStatus.Deferred, receiptStarted,
                ShutdownDeferReason.UnconfirmedHostClose);
            return;
        }

        Exception? audioStartupAdmissionFailure =
            _audioStartupAdmission.BeginClosing();
        if (audioStartupAdmissionFailure is not null)
        {
            _lifecycleOutcome.RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                audioStartupAdmissionFailure,
                "desktop.shutdown_failed",
                cleanup: true);
        }
        if (Interlocked.Exchange(ref _exitStarted, 1) != 0)
        {
            LogShutdownReceipt(ShutdownReceiptStage.Deferred,
                ShutdownReceiptStatus.Duplicate, receiptStarted,
                ShutdownDeferReason.AlreadyStarted);
            return;
        }

        LogShutdownReceipt(ShutdownReceiptStage.Coordinator,
            ShutdownReceiptStatus.Started, receiptStarted);
        bool fullyStopped = false;
        try
        {
            fullyStopped = await ShutdownAsync();
        }
        catch (Exception exception)
        {
            _lifecycleOutcome.RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                exception,
                "desktop.shutdown_failed",
                cleanup: true);
        }

        if (!fullyStopped)
        {
            Interlocked.Exchange(ref _exitStarted, 0);
            lock (_shutdownSync)
            {
                _shutdownTask = null;
            }
            _primaryInstance.Activated -= OnActivated;
            _primaryInstance.Activated += OnActivated;
            Log.Error("DesktopExitDeferredUnconfirmedShutdown");
            LogShutdownReceipt(ShutdownReceiptStage.Deferred,
                ShutdownReceiptStatus.Deferred, receiptStarted,
                ShutdownDeferReason.UnconfirmedShutdown);
            return;
        }

        Volatile.Write(ref _windowCloseAfterShutdown, 1);
        DesktopShutdownProbe.Write("WinUIExit", "Started");
        try
        {
            Exit();
            DesktopShutdownProbe.Write("WinUIExit", "Completed");
        }
        catch (Exception exception)
        {
            DesktopShutdownProbe.Write(
                "WinUIExit", "Failed", exception);
            throw;
        }
    }

    private static void LogShutdownReceipt(ShutdownReceiptStage stage,
        ShutdownReceiptStatus status, long startedAt,
        ShutdownDeferReason? reason = null)
    {
        try
        {
            long elapsed = stage == ShutdownReceiptStage.Closing
                ? 0
                : (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            Log.Information(
                "DesktopShutdownReceipt Stage={Stage} Status={Status} Reason={Reason} ProcessId={ProcessId} ElapsedMs={ElapsedMs}",
                stage, status, reason, Environment.ProcessId, elapsed);
        }
        catch (Exception)
        {
            // Diagnostic receipts are best effort and must never alter app exit.
        }
    }

    private Task<bool> ShutdownAsync()
    {
        lock (_shutdownSync)
        {
            return _shutdownTask ??= ShutdownCoreAsync();
        }
    }

    private async Task<bool> ShutdownCoreAsync()
    {
        long receiptStarted = Stopwatch.GetTimestamp();
        _primaryInstance.Activated -= OnActivated;
        bool writersStopped = false;
        bool launchReleased = false;
        bool shutdownFailed = false;
        bool detailedShutdownFailures = false;
        try
        {
            if (_shutdownCoordinator is not null)
            {
                writersStopped = await _shutdownCoordinator.StopAsync(
                    CancellationToken.None);
                foreach (DesktopLifecycleFailure failure in
                    _shutdownCoordinator.Failures)
                {
                    detailedShutdownFailures = true;
                    _lifecycleOutcome.RecordFailure(
                        failure.Phase,
                        failure.Code,
                        failure.ExceptionType,
                        failure.HResult,
                        cleanup: true);
                }
            }
            else
            {
                bool hasLaunchSession =
                    _managedSpaceLaunch is not null
                    || _legacyStartupSession is not null;
                bool hasMigrationWork =
                    _migrationRoots.Count != 0
                    || _recoveryRoot is not null
                    || _pendingMigrationTargetHost is not null
                    || _pendingMigrationTargetWindow is not null
                    || _pendingMigrationTargetRoot is not null
                    || _pendingMigrationTargetSession is not null
                    || _pendingMigrationTargetShutdown is not null
                    || _pendingSourceHostToClose is not null
                    || _pendingSourceWindowToClose is not null;
                writersStopped =
                    AppShutdownCoordinator
                        .CanCompleteWithoutShutdownCoordinator(
                            hasHost: _host is not null,
                            hasLaunchSession: hasLaunchSession,
                            hasMigrationWork: hasMigrationWork);
                if (!writersStopped)
                {
                    detailedShutdownFailures = true;
                    _lifecycleOutcome.RecordFailure(
                        DesktopLifecyclePhases.Shutdown,
                        "desktop.startup_abort_unconfirmed");
                    Log.Error(
                        "DesktopStartupAbortUnconfirmedShutdownGuard");
                }
            }
        }
        catch (Exception exception)
        {
            shutdownFailed = true;
            _lifecycleOutcome.RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                exception,
                "desktop.shutdown_failed",
                cleanup: true);
        }

        if (writersStopped)
        {
            launchReleased = await ReleaseLaunchAdmissionAsync();
            foreach (DesktopManagedSpaceMigrationRoot migrationRoot in
                _migrationRoots)
            {
                try
                {
                    await migrationRoot.DisposeAsync();
                }
                catch (Exception exception)
                {
                    launchReleased = false;
                    _lifecycleOutcome.RecordFailure(
                        DesktopLifecyclePhases.Shutdown,
                        exception,
                        "desktop.migration_lifetime_release_failed",
                        cleanup: true);
                }
            }
            if (_recoveryRoot is not null)
            {
                try
                {
                    await _recoveryRoot.DisposeAsync();
                    _recoveryRoot = null;
                }
                catch (Exception exception)
                {
                    launchReleased = false;
                    _lifecycleOutcome.RecordFailure(
                        DesktopLifecyclePhases.Shutdown,
                        exception,
                        "desktop.migration_recovery_lifetime_release_failed",
                        cleanup: true);
                }
            }
        }
        else if (!shutdownFailed && !detailedShutdownFailures)
        {
            _lifecycleOutcome.RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                "desktop.shutdown_incomplete",
                cleanup: true);
        }

        bool canExit = writersStopped && launchReleased && !shutdownFailed;
        if (!canExit)
            return false;

        try
        {
            AppInstance.GetCurrent().UnregisterKey();
        }
        catch (Exception exception)
        {
            _lifecycleOutcome.RecordFailure(
                DesktopLifecyclePhases.InstanceKeyRelease,
                exception,
                "desktop.instance_key_release_failed",
                cleanup: true);
        }

        DesktopShutdownProbe.Write(
            "TerminalReady", "Started");
        LogShutdownReceipt(ShutdownReceiptStage.TerminalReady,
            ShutdownReceiptStatus.Ready, receiptStarted);
        bool terminalReadyFailed = false;
        try
        {
            Log.CloseAndFlush();
        }
        catch (Exception exception)
        {
            terminalReadyFailed = true;
            DesktopShutdownProbe.Write(
                "TerminalReady", "Failed", exception);
            _lifecycleOutcome.RecordFailure(
                DesktopLifecyclePhases.Shutdown,
                exception,
                "desktop.logger_close_failed",
                cleanup: true);
        }
        finally
        {
            _lifecycleOutcome.MarkTerminal();
        }
        if (!terminalReadyFailed)
        {
            DesktopShutdownProbe.Write(
                "TerminalReady", "Completed");
        }

        return true;
    }

    private async Task<bool> ReleaseLaunchAdmissionAsync()
    {
        bool released = true;
        if (_legacyStartupSession is not null)
        {
            DesktopShutdownProbe.Write(
                "LegacyDrain", "Started");
            try
            {
                await _legacyStartupSession.CompleteDrainAsync(
                    CancellationToken.None);
                DesktopShutdownProbe.Write(
                    "LegacyDrain", "Completed");
            }
            catch (Exception exception)
            {
                released = false;
                DesktopShutdownProbe.Write(
                    "LegacyDrain", "Failed", exception);
                _lifecycleOutcome.RecordFailure(
                    DesktopLifecyclePhases.LegacyDrain,
                    exception,
                    "desktop.legacy_drain_failed",
                    cleanup: true);
            }
            finally
            {
                DesktopShutdownProbe.Write(
                    "LegacyRelease", "Started");
                try
                {
                    await _legacyStartupSession.DisposeAsync();
                    DesktopShutdownProbe.Write(
                        "LegacyRelease", "Completed");
                }
                catch (Exception exception)
                {
                    released = false;
                    DesktopShutdownProbe.Write(
                        "LegacyRelease", "Failed", exception);
                    _lifecycleOutcome.RecordFailure(
                        DesktopLifecyclePhases.LegacyRelease,
                        exception,
                        "desktop.legacy_release_failed",
                        cleanup: true);
                }
            }
        }

        if (_managedSpaceLaunch is not null)
        {
            try
            {
                await _managedSpaceLaunch.DisposeAsync();
            }
            catch (Exception exception)
            {
                released = false;
                _lifecycleOutcome.RecordFailure(
                    DesktopLifecyclePhases.ManagedRelease,
                    exception,
                    "desktop.managed_release_failed",
                    cleanup: true);
            }
        }

        return released;
    }

    private static void OnUnhandledException(
        object sender,
        Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        DesktopShutdownProbe.Write(
            "WinUIUnhandled", "Failed", args.Exception);
        Log.Error(args.Exception, "DesktopUnhandledUiException");
    }

    private static void OnDomainUnhandledException(
        object sender,
        System.UnhandledExceptionEventArgs args)
    {
        Log.Error(
            args.ExceptionObject as Exception,
            "DesktopUnhandledDomainException IsTerminating={IsTerminating}",
            args.IsTerminating);
    }

    private static void OnUnobservedTaskException(
        object? sender,
        UnobservedTaskExceptionEventArgs args)
    {
        Log.Error(args.Exception, "DesktopUnobservedTaskException");
        args.SetObserved();
    }

}
