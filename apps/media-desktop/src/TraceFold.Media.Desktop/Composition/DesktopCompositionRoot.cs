using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.UI.Dispatching;
using Serilog;
using TraceFold.Media.Application;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Interop;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Interop;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Preferences;
using TraceFold.Media.Desktop.Reading;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Infrastructure;
using TraceFold.Media.Infrastructure.Diagnostics;
using TraceFold.Media.Infrastructure.Interop;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Logging;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Desktop.Composition;

public static class DesktopCompositionRoot
{
    public static IHost BuildHost(
        AppDataPaths paths,
        UiPreferencesRuntime? uiPreferences = null,
        IDesktopManagedSpaceMigrationRecoveryController?
            migrationRecoveryController = null,
        IUiDispatcher? uiDispatcher = null) =>
        BuildHostCore(
            paths,
            uiPreferences,
            managedLease: null,
            spaceCoordinator: null,
            legacyWriterSession: null,
            ownedValidationLaunch: null,
            migrationService: null,
            migrationReviewPrompt: null,
            migrationRecoveryController,
            uiDispatcher);

    public static IHost BuildHost(
        AppDataPaths paths,
        JsonRootClaimCoordinator spaceCoordinator,
        ILegacyWriterSession legacyWriterSession,
        UiPreferencesRuntime uiPreferences,
        DesktopOwnedValidationLaunch? ownedValidationLaunch = null,
        IManagedSpaceMigrationService? migrationService = null,
        IManagedSpaceMigrationReviewPrompt? migrationReviewPrompt = null,
        IDesktopManagedSpaceMigrationRecoveryController?
            migrationRecoveryController = null,
        IUiDispatcher? uiDispatcher = null)
    {
        ArgumentNullException.ThrowIfNull(spaceCoordinator);
        ArgumentNullException.ThrowIfNull(legacyWriterSession);
        ArgumentNullException.ThrowIfNull(uiPreferences);
        return BuildHostCore(
            paths,
            uiPreferences,
            managedLease: null,
            spaceCoordinator,
            legacyWriterSession,
            ownedValidationLaunch,
            migrationService,
            migrationReviewPrompt,
            migrationRecoveryController,
            uiDispatcher);
    }

    public static IHost BuildManagedHost(
        AppDataPaths paths,
        IRootClaimLease managedLease,
        JsonRootClaimCoordinator spaceCoordinator,
        UiPreferencesRuntime uiPreferences,
        DesktopOwnedValidationLaunch? ownedValidationLaunch = null,
        IManagedSpaceMigrationService? migrationService = null,
        IManagedSpaceMigrationReviewPrompt? migrationReviewPrompt = null,
        IDesktopManagedSpaceMigrationRecoveryController?
            migrationRecoveryController = null)
    {
        ArgumentNullException.ThrowIfNull(managedLease);
        ArgumentNullException.ThrowIfNull(spaceCoordinator);
        ArgumentNullException.ThrowIfNull(uiPreferences);
        return BuildHostCore(
            paths,
            uiPreferences,
            managedLease,
            spaceCoordinator,
            legacyWriterSession: null,
            ownedValidationLaunch,
            migrationService,
            migrationReviewPrompt,
            migrationRecoveryController,
            uiDispatcher: null);
    }

    private static IHost BuildHostCore(
        AppDataPaths paths,
        UiPreferencesRuntime? uiPreferences,
        IRootClaimLease? managedLease,
        JsonRootClaimCoordinator? spaceCoordinator,
        ILegacyWriterSession? legacyWriterSession,
        DesktopOwnedValidationLaunch? ownedValidationLaunch,
        IManagedSpaceMigrationService? migrationService,
        IManagedSpaceMigrationReviewPrompt? migrationReviewPrompt,
        IDesktopManagedSpaceMigrationRecoveryController?
            migrationRecoveryController,
        IUiDispatcher? uiDispatcher)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Log.Logger = LoggingBootstrapper.CreateLogger(paths);

        return Host.CreateDefaultBuilder()
            .UseSerilog(Log.Logger, dispose: true)
            .ConfigureServices(services =>
            {
                services.AddSingleton(paths);
                services.AddSingleton(
                    uiPreferences
                    ?? new UiPreferencesRuntime(
                        new FileUiPreferencesStore(paths)));
                var spaceIdentity =
                    new DesktopSpaceIdentity(managedLease?.Context);
                services.AddSingleton(spaceIdentity);
                ReadOnlyIpcHostIdentity readOnlyIpcHostIdentity =
                    ReadOnlyIpcHostIdentity.Create();
                services.AddSingleton(readOnlyIpcHostIdentity);
                if (managedLease is not null)
                {
                    services.AddSingleton(managedLease);
                    if (managedLease is not IManagedSpaceOperations operations)
                    {
                        throw new InvalidOperationException(
                            "w1.managed_operations_owner_required");
                    }

                    services.AddSingleton(operations);
                }

                if (legacyWriterSession is not null)
                {
                    services.AddSingleton(legacyWriterSession);
                }

                services.AddSingleton<IUiStringProvider, MrtUiStringProvider>();
                services.AddSingleton<DesktopSpaceIdentityPresentation>(
                    provider => new DesktopSpaceIdentityPresentation(
                        spaceIdentity,
                        provider.GetRequiredService<IUiStringProvider>()));
                services.AddSingleton<UiPreferencesViewModel>();
                services.AddMediaApplication();
                services.Replace(
                    ServiceDescriptor.Singleton<IMediaPreviewResolver>(
                        provider => new TrackedMediaPreviewResolver(
                            provider.GetRequiredService<MediaPreviewResolver>(),
                            provider.GetRequiredService<
                                IMediaOperationCoordinator>(),
                            provider.GetService<
                                LibraryLifecycleContentUseRegistry>())));
                services.AddSingleton<
                    IThumbnailPresentationLoader,
                    TrackedThumbnailPresentationLoader>();
                services.AddSingleton<IUiWriteGate, UiWriteGate>();
                services.AddSingleton<
                    IStorageUsageFolderOpener,
                    WindowsStorageUsageFolderOpener>();
                services.AddSingleton<ICreatedBackupFolderOpener>(
                    provider => new WindowsCreatedBackupFolderOpener(
                        provider.GetRequiredService<IRootIdentityProbe>(),
                        provider.GetRequiredService<DesktopSpaceIdentity>(),
                        provider.GetRequiredService<IUiWriteGate>()));
                services.AddSingleton<
                    IReadOnlyIpcListenerFactory,
                    NamedPipeReadOnlyIpcListenerFactory>();
                services.AddSingleton(provider =>
                    new ReadOnlyIpcHostTarget(
                        managedLease,
                        provider.GetRequiredService<RuntimeDiagnosticOptions>()
                            .ProductIdentity.ProductVersion,
                        readOnlyIpcHostIdentity));
                services.AddSingleton(provider =>
                    new Lazy<IInteropReadHostUseFactory>(
                        () => new CurrentHostInteropReadUseFactory(
                            provider.GetRequiredService<
                                Lazy<JsonRootClaimCoordinator>>().Value,
                            managedLease,
                            paths),
                        LazyThreadSafetyMode.ExecutionAndPublication));
                services.AddSingleton<IInteropReadHostUseFactory>(provider =>
                    provider.GetRequiredService<
                        Lazy<IInteropReadHostUseFactory>>().Value);
                services.AddSingleton(provider =>
                    new ReadOnlyIpcAccessService(
                        provider.GetRequiredService<ReadOnlyIpcHostTarget>(),
                        provider.GetRequiredService<IUnifiedSearchService>(),
                        provider.GetRequiredService<
                            IReadOnlyIpcListenerFactory>(),
                        provider.GetRequiredService<
                            Lazy<IInteropReadHostUseFactory>>(),
                        softwareImports: provider.GetRequiredService<
                            IRecentSoftwareImportService>(),
                        processingHistory: provider.GetRequiredService<
                            IPreprocessingHistoryService>()));
                services.AddSingleton<IInteropReadSessionProvider>(provider =>
                    provider.GetRequiredService<ReadOnlyIpcAccessService>());
                services.AddSingleton<IReadOnlyIpcShutdown>(provider =>
                    provider.GetRequiredService<ReadOnlyIpcAccessService>());
                if (ownedValidationLaunch is not null)
                {
                    if (!ReferenceEquals(
                            ownedValidationLaunch.Coordinator,
                            spaceCoordinator))
                    {
                        throw new InvalidOperationException(
                            "w1.owned_validation_coordinator_mismatch");
                    }
                    services.AddSingleton<IRootIdentityProbe>(
                        ownedValidationLaunch.IdentityProbe);
                    services.AddSingleton<IOwnedValidationChildMarkerSource>(
                        ownedValidationLaunch);
                }
                if (managedLease is null)
                {
                    services.AddMediaInfrastructureWithPaths(paths);
                }
                else
                {
                    services.AddMediaManagedSpaceInfrastructure(
                        paths,
                        managedLease);
                }
                services.AddSingleton<WindowContext>();
                services.AddSingleton<IFolderPicker, WindowsFolderPicker>();
                services.AddSingleton<IFilePathPicker, WindowsFilePathPicker>();
                services.AddSingleton<
                    IManagedSpaceExecutablePathProvider,
                    CurrentProcessManagedSpaceExecutablePathProvider>();
                if (spaceCoordinator is not null)
                {
                    JsonRootClaimCoordinator registeredCoordinator =
                        spaceCoordinator;
                    services.AddSingleton(registeredCoordinator);
                    services.AddSingleton(
                        new Lazy<JsonRootClaimCoordinator>(
                            () => registeredCoordinator,
                            LazyThreadSafetyMode.ExecutionAndPublication));
                }
                else
                {
                    services.AddSingleton(
                        new Lazy<JsonRootClaimCoordinator>(
                            CurrentUserSpaceServicesFactory.CreateProduction,
                            LazyThreadSafetyMode.ExecutionAndPublication));
                    services.AddSingleton(provider =>
                        provider
                            .GetRequiredService<Lazy<JsonRootClaimCoordinator>>()
                            .Value);
                }

                services.AddSingleton<IManagedSpaceOpener>(provider =>
                    provider.GetRequiredService<JsonRootClaimCoordinator>());
                services.AddSingleton<IManagedSpaceCreator>(provider =>
                    provider.GetRequiredService<JsonRootClaimCoordinator>());
                services.AddSingleton<ILegacyWriterAdmission>(provider =>
                    provider.GetRequiredService<JsonRootClaimCoordinator>());
                services.AddSingleton<IRootClaimCoordinator>(provider =>
                    provider.GetRequiredService<JsonRootClaimCoordinator>());
                services.AddSingleton<IDataSpacesBackend>(provider =>
                    new DataSpacesBackend(
                        provider.GetRequiredService<IProcessStarter>(),
                        provider.GetRequiredService<
                            IManagedSpaceExecutablePathProvider>(),
                        provider.GetRequiredService<
                            Lazy<JsonRootClaimCoordinator>>(),
                        provider.GetService<
                            IOwnedValidationChildMarkerSource>(),
                        provider.GetRequiredService<IRootIdentityProbe>()));
                services.AddSingleton<IManagedSpaceRenameDialogService,
                    WindowsManagedSpaceRenameDialogService>();
                services.AddSingleton<IDataProtectionBackend, DataProtectionBackend>();
                services.AddSingleton<IDebounceScheduler, ProductionDebounceScheduler>();
                services.AddTransient<PageRefreshLoop>();
                services.AddTransient<IPageRefreshLoop>(provider =>
                    provider.GetRequiredService<PageRefreshLoop>());
                services.AddSingleton<IMetadataEditorRegistry, MetadataEditorRegistry>();
                services.AddSingleton<IConflictDialogService, WindowsConflictDialogService>();
                services.AddSingleton<IBatchMetadataDialogService,
                    WindowsBatchMetadataDialogService>();
                services.AddSingleton<ILibraryBatchEditDialogService,
                    WindowsLibraryBatchEditDialogService>();
                services.AddSingleton<ILibraryMissingRecordDialogService,
                    WindowsLibraryMissingRecordDialogService>();
                services.AddSingleton<
                    IEBookReaderBookmarkDeleteConfirmationService,
                    WindowsEBookReaderBookmarkDeleteConfirmationService>();
                services.AddSingleton<ILibraryLifecycleActionDialogService,
                    WindowsLibraryLifecycleActionDialogService>();
                services.AddSingleton<ISoftwareImportDialogService,
                    WindowsSoftwareImportDialogService>();
                services.AddSingleton<ISoftwareLaunchDialogService,
                    WindowsSoftwareLaunchDialogService>();
                services.AddSingleton<
                    ISoftwareSourceCleanupDialogService,
                    WindowsSoftwareSourceCleanupDialogService>();
                services.AddSingleton<ITaxonomyMaintenanceDialogService,
                    WindowsTaxonomyMaintenanceDialogService>();
                services.AddSingleton<IBatchIngestConfirmationService,
                    WindowsBatchIngestConfirmationService>();
                services.AddSingleton<IUiDispatcher>(_ =>
                    uiDispatcher
                    ?? new DispatcherQueueAdapter(
                        DispatcherQueue.GetForCurrentThread()
                        ?? throw new InvalidOperationException(
                            "The desktop UI dispatcher is unavailable.")));
                services.AddSingleton<ComicReaderWriteAdmission>();
                services.AddSingleton<IComicReaderWriteAdmission>(provider =>
                    provider.GetRequiredService<ComicReaderWriteAdmission>());
                services.AddSingleton<IComicEditorViewModelFactory,
                    ComicReaderEditorViewModelFactory>();
                services.AddSingleton<IComicEditorWindowFactory,
                    ComicEditorWindowFactory>();
                services.AddSingleton<AudioSessionHub>();
                services.AddSingleton<IAudioLibrarySessionProvider>(provider =>
                    new AudioLibrarySessionProvider(
                        new Lazy<IAudioSourceAccessFactory>(
                            () => provider.GetRequiredService<
                                IAudioSourceAccessFactory>(),
                            LazyThreadSafetyMode.ExecutionAndPublication),
                        new Lazy<IAudioQueueProgressStoreFactory>(
                            () => provider.GetRequiredService<
                                IAudioQueueProgressStoreFactory>(),
                            LazyThreadSafetyMode.ExecutionAndPublication),
                        new Lazy<AudioSessionHub>(
                            () => provider.GetRequiredService<AudioSessionHub>(),
                            LazyThreadSafetyMode.ExecutionAndPublication),
                        provider.GetRequiredService<IUiDispatcher>()));
                services.AddSingleton(provider => new AudioPlayerViewModel(
                    provider.GetRequiredService<IUiDispatcher>(),
                    provider.GetRequiredService<IUiStringProvider>(),
                    provider.GetService<IAudioLibrarySessionProvider>(),
                    provider.GetRequiredService<
                        ILibraryQueryService>(),
                    provider.GetRequiredService<
                        ILibraryActivityNotifier>()));
                services.AddSingleton<IAudioTransportSource>(provider =>
                    provider.GetRequiredService<AudioPlayerViewModel>());
                services.AddSingleton<
                    ISystemMediaTransportAdapter,
                    WindowsSystemMediaTransportAdapter>();
                services.AddSingleton(provider =>
                    new AudioTransportController(
                        provider.GetRequiredService<IAudioTransportSource>(),
                        provider.GetRequiredService<
                            ISystemMediaTransportAdapter>(),
                        provider.GetRequiredService<WindowContext>()
                            .GetWindowHandle,
                        provider.GetRequiredService<IUiDispatcher>(),
                        provider.GetRequiredService<IUiStringProvider>()));
                services.AddSingleton<IAudioTransportShutdown>(provider =>
                    new AudioTransportShutdown(
                        provider.GetRequiredService<
                            AudioTransportController>()));
                services.AddSingleton<ShellViewModel>();
                services.AddSingleton<ReadOnlyIpcViewModel>();
                services.AddSingleton<SettingsViewModel>();
                services.AddSingleton<DataSpacesViewModel>();
                services.AddSingleton<StorageUsageViewModel>();
                services.AddSingleton<IManagedSpaceMigrationReviewPrompt>(
                    migrationReviewPrompt
                    ?? new UnavailableManagedSpaceMigrationReviewPrompt());
                services.AddSingleton<IManagedSpaceMigrationService>(
                    migrationService
                    ?? new UnavailableManagedSpaceMigrationService());
                services.AddSingleton<IDesktopManagedSpaceMigrationController>(
                    migrationService as IDesktopManagedSpaceMigrationController
                    ?? new UnavailableManagedSpaceMigrationService());
                services.AddSingleton<ManagedSpaceMigrationViewModel>();
                services.AddSingleton<
                    IDesktopManagedSpaceMigrationRecoveryController>(
                    migrationRecoveryController
                    ?? new UnavailableManagedSpaceMigrationRecoveryController());
                services.AddSingleton<
                    ManagedSpaceMigrationRecoveryViewModel>();
                services.AddSingleton<DataProtectionViewModel>();
                services.AddTransient<MetadataEditorViewModel>();
                services.AddSingleton<InboxInspectorViewModel>();
                services.AddSingleton<InboxSelectionViewModel>();
                services.AddSingleton<InboxBatchSummaryViewModel>();
                services.AddSingleton<InboxViewModel>();
                services.AddSingleton<ComicReaderViewModel>();
                services.AddSingleton<ComicEditorWindowCoordinator>();
                services.AddSingleton<IComicReadingWindowRoute>(provider =>
                    provider.GetRequiredService<
                        ComicEditorWindowCoordinator>());
                services.AddSingleton<IReadingProgressWindowFactory,
                    ReadingProgressWindowFactory>();
                services.AddSingleton<IEBookReadingProgressOpenRoute,
                    LibraryEBookReadingProgressRoute>();
                services.AddSingleton<ReadingProgressWindowCoordinator>();
                services.AddSingleton<
                    IPdfDocumentRenderer,
                    WindowsPdfDocumentRenderer>();
                services.AddSingleton<EBookPdfReaderViewModel>();
                services.AddSingleton<EBookBookmarkSearchViewModel>();
                services.AddSingleton<IEBookReaderShutdown>(provider =>
                    new EBookPdfReaderShutdown(
                        provider.GetRequiredService<
                            EBookPdfReaderViewModel>()));
                services.AddSingleton<IComicReaderShutdown>(
                    provider => new CompositeReaderShutdown(
                        new ReadingProgressAndComicReaderShutdown(
                            provider.GetRequiredService<
                                ReadingProgressWindowCoordinator>(),
                            provider.GetRequiredService<
                                ComicReaderViewModel>(),
                            provider.GetRequiredService<
                                ComicEditorWindowCoordinator>()),
                        provider.GetRequiredService<
                            IEBookReaderShutdown>()));
                services.AddSingleton<LibraryInspectorViewModel>();
                services.AddSingleton<LibrarySelectionViewModel>();
                services.AddSingleton<LibraryMissingRecordsViewModel>();
                services.AddSingleton<LibraryFilterViewModel>();
                services.AddSingleton<LibraryViewModel>();
                services.AddSingleton<TaxonomyViewModel>();
                services.AddSingleton<ISearchTargetSelection>(provider =>
                    new SearchTargetSelection(
                        provider.GetRequiredService<InboxViewModel>(),
                        provider.GetRequiredService<LibraryViewModel>(),
                        provider.GetRequiredService<TaxonomyViewModel>()));
                services.AddSingleton<SearchNavigationAdapter>(provider =>
                    new SearchNavigationAdapter(
                        provider.GetRequiredService<IMetadataEditorRegistry>(),
                        provider.GetRequiredService<IUiWriteGate>(),
                        provider.GetRequiredService<ShellViewModel>(),
                        provider.GetRequiredService<ISearchTargetSelection>(),
                        provider.GetService<IRecentSoftwareImportService>(),
                        provider.GetRequiredService<ITaxonomyLookup>()));
                services.AddSingleton<ISearchNavigationAdapter>(provider =>
                    provider.GetRequiredService<SearchNavigationAdapter>());
                services.AddSingleton<ILibraryAssetNavigationAdapter>(provider =>
                    provider.GetRequiredService<SearchNavigationAdapter>());
                services.AddSingleton<ITaxonomyLibraryNavigationAdapter>(provider =>
                    provider.GetRequiredService<SearchNavigationAdapter>());
                services.AddSingleton<
                    IReadingProgressLibrarySelectionInspector,
                    ReadingProgressLibrarySelectionInspector>();
                services.AddSingleton<
                    IReadingProgressMainWindowActivator,
                    ReadingProgressMainWindowActivator>();
                services.AddSingleton<
                    IReadingProgressLibraryNavigationRoute,
                    ReadingProgressLibraryNavigationRoute>();
                services.AddSingleton<ISoftwareImportNavigationAdapter>(
                    provider => provider.GetRequiredService<
                        SearchNavigationAdapter>());
                services.AddSingleton<SearchPageViewModel>();
                services.AddSingleton<
                    IPreprocessingHistoryOutputShell,
                    WindowsPreprocessingHistoryOutputShell>();
                services.AddSingleton<
                    IPreprocessingHistoryOutputOpener,
                    WindowsPreprocessingHistoryOutputOpener>();
                services.AddSingleton<ActivityPageViewModel>();
                services.AddSingleton<IProcessStarter, WindowsProcessStarter>();
                services.AddSingleton<IDiagnosticClipboardPlatform,
                    WindowsDiagnosticClipboardPlatform>();
                services.AddSingleton<IDiagnosticClipboardService,
                    WindowsDiagnosticClipboardService>();
                services.AddSingleton<IRegisteredLogFolderService,
                    WindowsRegisteredLogFolderService>();
                services.AddSingleton<SystemDiagnosticsViewModel>();
                services.AddSingleton<IAssetRevealService, WindowsAssetRevealService>();
                services.AddSingleton<IRecoveryRevealService,
                    WindowsRecoveryRevealService>();
                services.AddSingleton<InboxPage>();
                services.AddSingleton<LibraryPage>();
                services.AddSingleton<TaxonomyPage>();
                services.AddSingleton<SearchPage>();
                services.AddSingleton<ActivityPage>();
                services.AddSingleton<SettingsPage>();
                services.AddSingleton<ShellPage>();
                services.AddSingleton<MainWindow>();
            })
            .Build();
    }
}
