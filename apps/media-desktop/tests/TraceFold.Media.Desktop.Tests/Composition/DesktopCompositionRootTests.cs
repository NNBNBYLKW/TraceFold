using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using System.Security.Principal;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.StorageUsage;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Composition;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Preferences;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.Workers;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Composition;

public sealed class DesktopCompositionRootTests
{
    [Fact]
    public async Task Audio_lifecycle_producer_is_resolved_after_host_start_before_window()
    {
        string source = await File.ReadAllTextAsync(
            DesktopSource("App.xaml.cs"),
            TestContext.Current.CancellationToken);

        AssertProducerOrder(
            source,
            "await _host.StartAsync();",
            "MainWindow window =");
        AssertProducerOrder(
            source,
            "await targetHost.StartAsync(cancellationToken);",
            "targetWindow =");
    }

    [Fact]
    public async Task Composition_has_one_processor_and_one_processing_worker()
    {
        string container = Path.Combine(
            Path.GetTempPath(),
            $"tracefold-composition-{Guid.NewGuid():N}");
        string root = Path.Combine(container, "data");
        string registry = Path.Combine(container, "registry");
        Directory.CreateDirectory(root);
        var paths = new AppDataPaths(
            root,
            Path.Combine(root, "media-desktop.db"),
            Path.Combine(root, "logs"),
            Path.Combine(root, "work"));

        ILegacyStartupSession? session = null;
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            string userScope = identity.User?.Value
                ?? throw new InvalidOperationException(
                    "The test Windows identity has no user SID.");
            var coordinator = new JsonRootClaimCoordinator(
                new SpaceRegistryLocation(registry, userScope),
                new Win32RootIdentityResolver(),
                Guid.NewGuid());
            session = await coordinator.BeginLegacyStartupAsync(
                root,
                TestContext.Current.CancellationToken);
            var preferences = new UiPreferencesRuntime(
                new SessionUiPreferencesStore(paths));
            using IHost host = DesktopCompositionRoot.BuildHost(
                paths,
                coordinator,
                session,
                preferences,
                uiDispatcher: new ImmediateUiDispatcher());

            IMediaProcessor processor = Assert.Single(
                host.Services.GetServices<IMediaProcessor>());
            Assert.IsType<Mp4M4aMergeProcessor>(processor);
            Assert.Single(
                host.Services.GetServices<IHostedService>(),
                service => service is ProcessingQueueWorker);
            Assert.IsType<WindowsConflictDialogService>(
                host.Services.GetRequiredService<IConflictDialogService>());
            Assert.IsType<WindowsBatchMetadataDialogService>(
                host.Services.GetRequiredService<IBatchMetadataDialogService>());
            Assert.IsType<WindowsLibraryBatchEditDialogService>(
                host.Services.GetRequiredService<ILibraryBatchEditDialogService>());
            Assert.IsType<WindowsLibraryMissingRecordDialogService>(
                host.Services.GetRequiredService<ILibraryMissingRecordDialogService>());
            Assert.IsType<EfLibraryMissingRecordComicVolumeProbe>(
                host.Services.GetRequiredService<
                    ILibraryMissingRecordComicVolumeProbe>());
            Assert.IsType<WindowsLibraryLifecycleActionDialogService>(
                host.Services.GetRequiredService<
                    ILibraryLifecycleActionDialogService>());
            var softwareImport = Assert.IsType<
                WindowsSoftwareImportDialogService>(
                    host.Services.GetRequiredService<
                        ISoftwareImportDialogService>());
            Assert.Same(
                host.Services.GetRequiredService<
                    DesktopSpaceIdentityPresentation>(),
                softwareImport.SpaceIdentity);
            var batchIngest = Assert.IsType<
                WindowsBatchIngestConfirmationService>(
                    host.Services.GetRequiredService<
                        IBatchIngestConfirmationService>());
            Assert.Same(
                host.Services.GetRequiredService<
                    DesktopSpaceIdentityPresentation>(),
                batchIngest.SpaceIdentity);
            ITaxonomyMaintenanceDialogService taxonomyDialogs = Assert.Single(
                host.Services.GetServices<ITaxonomyMaintenanceDialogService>());
            Assert.IsType<WindowsTaxonomyMaintenanceDialogService>(
                taxonomyDialogs);
            Assert.Same(
                host.Services.GetRequiredService<TaxonomyViewModel>(),
                host.Services.GetRequiredService<TaxonomyViewModel>());
            Assert.Same(
                host.Services.GetRequiredService<LibraryMissingRecordsViewModel>(),
                host.Services.GetRequiredService<LibraryMissingRecordsViewModel>());
            Assert.IsType<WindowsDiagnosticClipboardPlatform>(
                host.Services.GetRequiredService<IDiagnosticClipboardPlatform>());
            Assert.IsType<WindowsDiagnosticClipboardService>(
                host.Services.GetRequiredService<IDiagnosticClipboardService>());
            Assert.IsType<WindowsRegisteredLogFolderService>(
                host.Services.GetRequiredService<IRegisteredLogFolderService>());
            Assert.Same(
                host.Services.GetRequiredService<SystemDiagnosticsViewModel>(),
                host.Services.GetRequiredService<SystemDiagnosticsViewModel>());
            Assert.Same(
                host.Services.GetRequiredService<AudioPlayerViewModel>(),
                host.Services.GetRequiredService<AudioPlayerViewModel>());
            Assert.Same(
                host.Services.GetRequiredService<SearchPageViewModel>(),
                host.Services.GetRequiredService<SearchPageViewModel>());
            Assert.Same(
                host.Services.GetRequiredService<ActivityPageViewModel>(),
                host.Services.GetRequiredService<ActivityPageViewModel>());
            Assert.IsType<ReadingProgressLibraryNavigationRoute>(
                host.Services.GetRequiredService<
                    IReadingProgressLibraryNavigationRoute>());
            Assert.IsType<ReadingProgressLibrarySelectionInspector>(
                host.Services.GetRequiredService<
                    IReadingProgressLibrarySelectionInspector>());
            Assert.IsType<ReadingProgressMainWindowActivator>(
                host.Services.GetRequiredService<
                    IReadingProgressMainWindowActivator>());
            Assert.IsType<PreprocessingHistoryService>(
                host.Services.GetRequiredService<
                    IPreprocessingHistoryService>());
            Assert.IsType<ProcessingCommandService>(
                host.Services.GetRequiredService<
                    IProcessingHistoryRetryCommand>());
            Assert.Same(
                host.Services.GetRequiredService<StorageUsageViewModel>(),
                host.Services.GetRequiredService<StorageUsageViewModel>());
            Assert.Same(
                host.Services.GetRequiredService<ICurrentActivityService>(),
                host.Services.GetRequiredService<CurrentActivityService>());
            Assert.Same(
                host.Services.GetRequiredService<IStorageUsageService>(),
                host.Services.GetRequiredService<StorageUsageService>());
            Assert.IsType<UnifiedSearchService>(
                host.Services.GetRequiredService<IUnifiedSearchService>());
            Assert.IsType<TrackedMediaPreviewResolver>(
                host.Services.GetRequiredService<IMediaPreviewResolver>());
            Assert.IsType<TrackedThumbnailPresentationLoader>(
                host.Services.GetRequiredService<
                    IThumbnailPresentationLoader>());
            Assert.IsType<UnavailableManagedSpaceMigrationService>(
                host.Services.GetRequiredService<
                    IManagedSpaceMigrationService>());
            Assert.IsType<UnavailableManagedSpaceMigrationService>(
                host.Services.GetRequiredService<
                    IDesktopManagedSpaceMigrationController>());
            Assert.IsType<UnavailableManagedSpaceMigrationRecoveryController>(
                host.Services.GetRequiredService<
                    IDesktopManagedSpaceMigrationRecoveryController>());
            IServiceProviderIsService serviceProbe =
                host.Services.GetRequiredService<IServiceProviderIsService>();
            Assert.True(serviceProbe.IsService(typeof(TaxonomyPage)));
            Assert.True(serviceProbe.IsService(typeof(SearchPage)));
            Assert.True(serviceProbe.IsService(typeof(ActivityPage)));
            Assert.True(serviceProbe.IsService(typeof(ISearchNavigationAdapter)));
            Assert.True(serviceProbe.IsService(
                typeof(ISoftwareImportNavigationAdapter)));
            Assert.True(serviceProbe.IsService(
                typeof(ISoftwareLaunchCatalogReader)));
            Assert.True(serviceProbe.IsService(
                typeof(ISoftwareLaunchHistoryReader)));
            Assert.IsType<EfSoftwareLaunchCatalogReader>(
                host.Services.GetRequiredService<
                    ISoftwareLaunchCatalogReader>());
            Assert.IsType<EfSoftwareLaunchLedgerStore>(
                host.Services.GetRequiredService<
                    ISoftwareLaunchHistoryReader>());
            Assert.False(serviceProbe.IsService(
                typeof(ISoftwareLaunchChoiceReader)));
            Assert.False(serviceProbe.IsService(
                typeof(ISoftwareLaunchService)));
            Assert.False(serviceProbe.IsService(
                typeof(ISoftwarePackageImportService)));
            Assert.True(serviceProbe.IsService(typeof(IStorageUsageService)));
            Assert.True(serviceProbe.IsService(typeof(SettingsPage)));
        }
        finally
        {
            if (session is not null)
            {
                try
                {
                    await session.CompleteDrainAsync(CancellationToken.None);
                }
                finally
                {
                    await session.DisposeAsync();
                }
            }

            if (Directory.Exists(container))
            {
                Directory.Delete(container, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Managed_host_keeps_read_and_launch_capabilities()
    {
        string container = Path.Combine(
            Path.GetTempPath(),
            $"tracefold-managed-composition-{Guid.NewGuid():N}");
        string spaces = Path.Combine(container, "spaces");
        string registry = Path.Combine(container, "registry");
        Directory.CreateDirectory(spaces);
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            string userScope = identity.User?.Value
                ?? throw new InvalidOperationException(
                    "The test Windows identity has no user SID.");
            var resolver = new Win32RootIdentityResolver();
            var coordinator = new JsonRootClaimCoordinator(
                new SpaceRegistryLocation(registry, userScope),
                resolver,
                Guid.NewGuid());
            ManagedSpaceCreationResult created =
                await new ManagedSpaceCreationService(
                    coordinator,
                    resolver).CreateAsync(
                    new ManagedSpaceCreationRequest(
                        "Managed software host",
                        spaces,
                        "managed-software",
                        ManagedSpaceNamespaceIntent
                            .BootstrapNewNamespace),
                    TestContext.Current.CancellationToken);
            Assert.True(created.Ready);
            SpaceContext context =
                await coordinator.ResolveRegisteredReadyAsync(
                    created.SpaceId,
                    TestContext.Current.CancellationToken);
            await using IRootClaimLease lease =
                await coordinator.AcquireAsync(
                    new RootClaimRequest(
                        context,
                        RootClaimOperation.OpenExistingSpace,
                        RootWriterBoundary
                            .CooperatingManagedWritersOnly,
                        []),
                    TestContext.Current.CancellationToken);
            var preferences = new UiPreferencesRuntime(
                new SessionUiPreferencesStore(created.Paths));

            using IHost host =
                DesktopCompositionRoot.BuildManagedHost(
                    created.Paths,
                    lease,
                    coordinator,
                    preferences);
            IServiceProviderIsService probe =
                host.Services.GetRequiredService<
                    IServiceProviderIsService>();

            Assert.IsType<EfSoftwareLaunchCatalogReader>(
                host.Services.GetRequiredService<
                    ISoftwareLaunchCatalogReader>());
            Assert.True(probe.IsService(
                typeof(ISoftwareLaunchChoiceReader)));
            Assert.True(probe.IsService(
                typeof(ISoftwareLaunchService)));
            Assert.True(probe.IsService(
                typeof(ISoftwarePackageImportService)));
        }
        finally
        {
            if (Directory.Exists(container))
            {
                Directory.Delete(container, recursive: true);
            }
        }
    }

    [Fact]
    public void Software_import_navigation_reuses_the_shared_search_adapter()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            $"tracefold-software-import-navigation-{Guid.NewGuid():N}");
        var paths = new AppDataPaths(
            root,
            Path.Combine(root, "media-desktop.db"),
            Path.Combine(root, "logs"),
            Path.Combine(root, "work"));

        try
        {
            using IHost host = DesktopCompositionRoot.BuildHost(paths);
            IServiceProviderIsService serviceProbe =
                host.Services.GetRequiredService<IServiceProviderIsService>();

            Assert.True(serviceProbe.IsService(
                typeof(ISearchNavigationAdapter)));
            Assert.True(serviceProbe.IsService(
                typeof(ISoftwareImportNavigationAdapter)));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Data_protection_backend_uses_the_production_launch_gate()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            $"tracefold-data-protection-composition-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var paths = new AppDataPaths(
            root,
            Path.Combine(root, "media-desktop.db"),
            Path.Combine(root, "logs"),
            Path.Combine(root, "work"));

        try
        {
            var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(
                    new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                    {
                        DataSource = paths.DatabasePath,
                        Mode = Microsoft.Data.Sqlite.SqliteOpenMode
                            .ReadWriteCreate,
                        Pooling = false
                    }.ToString())
                .Options;
            await using (var database =
                         new MediaDesktopDbContext(options))
            {
                await database.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
            }

            using IHost host = DesktopCompositionRoot.BuildHost(
                paths,
                uiDispatcher: new ImmediateUiDispatcher());
            ISoftwareLaunchAdmissionGate gate =
                host.Services.GetRequiredService<
                    ISoftwareLaunchAdmissionGate>();
            ISoftwareLaunchMaintenanceLease held =
                await gate.SealForMaintenanceAsync(
                    TestContext.Current.CancellationToken);
            try
            {
                IDataProtectionBackend backend =
                    host.Services.GetRequiredService<
                        IDataProtectionBackend>();
                DataProtectionViewModel viewModel =
                    host.Services.GetRequiredService<
                        DataProtectionViewModel>();
                InboxViewModel inboxViewModel =
                    host.Services.GetRequiredService<InboxViewModel>();
                ICreatedBackupFolderOpener createdBackupFolderOpener =
                    host.Services.GetRequiredService<
                        ICreatedBackupFolderOpener>();
                DesktopSpaceIdentityPresentation spaceIdentity =
                    host.Services.GetRequiredService<
                        DesktopSpaceIdentityPresentation>();
                Assert.Same(
                    backend,
                    typeof(DataProtectionViewModel)
                        .GetField(
                            "_backend",
                            System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic)!
                        .GetValue(viewModel));
                Assert.Same(
                    spaceIdentity,
                    typeof(DataProtectionViewModel)
                        .GetField(
                            "_spaceIdentity",
                            System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic)!
                        .GetValue(viewModel));
                Assert.Same(
                    spaceIdentity,
                    typeof(InboxViewModel)
                        .GetField(
                            "_spaceIdentity",
                            System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic)!
                        .GetValue(inboxViewModel));
                Assert.Same(
                    createdBackupFolderOpener,
                    typeof(DataProtectionViewModel)
                        .GetField(
                            "_createdBackupFolderOpener",
                            System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic)!
                        .GetValue(viewModel));

                UserDataProtectionBackupException exception =
                    await Assert.ThrowsAsync<
                        UserDataProtectionBackupException>(() =>
                        backend.CreateBackupAsync(
                            new UserDataProtectionBackupRequest(
                                Path.Combine(
                                    root,
                                    "backup-parent"),
                                "metadata-only",
                                UserDataBackupIntent.MetadataOnly),
                            TestContext.Current.CancellationToken));

                Assert.Equal(
                    "backup.software_launch_unknown",
                    exception.Failure.Code);
            }
            finally
            {
                await held.DisposeAsync();
            }
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static void AssertProducerOrder(
        string source,
        string startMarker,
        string windowMarker)
    {
        int start = source.IndexOf(
            startMarker,
            StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing marker: {startMarker}");
        int producer = source.IndexOf(
            "IAudioSourceAccessFactory>();",
            start,
            StringComparison.Ordinal);
        Assert.True(producer > start, "Audio producer was not initialized after Host start.");
        int window = source.IndexOf(
            windowMarker,
            start,
            StringComparison.Ordinal);
        Assert.True(window > producer, "Window was created before the Audio producer.");
    }

    private static string DesktopSource(string relativePath)
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            string candidate = Path.Combine(
                current.FullName,
                "apps",
                "media-desktop",
                "src",
                "TraceFold.Media.Desktop",
                relativePath);
            if (File.Exists(candidate))
                return candidate;
            current = current.Parent;
        }

        throw new FileNotFoundException(
            $"Desktop source is missing: {relativePath}");
    }

    private sealed class ImmediateUiDispatcher : IUiDispatcher
    {
        public void Enqueue(Action callback)
        {
            ArgumentNullException.ThrowIfNull(callback);
            callback();
        }
    }
}
