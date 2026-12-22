using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Diagnostics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Application.StorageUsage;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Audio;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Diagnostics;
using TraceFold.Media.Infrastructure.Ingest;
using TraceFold.Media.Infrastructure.LibraryLifecycle;
using TraceFold.Media.Infrastructure.MediaTools;
using TraceFold.Media.Infrastructure.Paths;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.SavedViews;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Software;
using TraceFold.Media.Infrastructure.Spaces;
using TraceFold.Media.Infrastructure.StorageUsage;
using TraceFold.Media.Infrastructure.Workers;

namespace TraceFold.Media.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddMediaInfrastructure(
        this IServiceCollection services,
        string? dataRootOverride = null,
        string? mediaToolRootOverride = null)
    {
        return AddMediaInfrastructureCore(
            services,
            new LocalAppDataPathProvider(dataRootOverride),
            mediaToolRootOverride);
    }

    /// <summary>
    /// Registers infrastructure using the caller's complete paths without deriving
    /// them from a data root or consulting the data-root environment variable.
    /// </summary>
    public static IServiceCollection AddMediaInfrastructureWithPaths(
        this IServiceCollection services,
        AppDataPaths paths,
        string? mediaToolRootOverride = null)
    {
        AddMediaInfrastructureCore(
            services,
            new ExplicitAppDataPathProvider(paths),
            mediaToolRootOverride);
        AddMediaAudioInfrastructure(services, managedLease: null);
        return services;
    }

    /// <summary>
    /// Registers an already acquired managed-v1 space. The caller retains the
    /// genuine live lease until all consumers stop; registration grants no OS
    /// permissions. Before Host.StartAsync, explicitly await LoadAsync on the
    /// registered IDirectorySettingsStore so unsafe persisted folders fail first.
    /// Factory connections use ReadWrite instead of ReadWriteCreate.
    /// </summary>
    public static IServiceCollection AddMediaManagedSpaceInfrastructure(
        this IServiceCollection services,
        AppDataPaths paths,
        IRootClaimLease managedLease,
        string? mediaToolRootOverride = null)
    {
        ManagedSpaceDirectorySettingsBoundary.RequireMatchingPaths(paths, managedLease);
        AddMediaInfrastructureCore(services, new ExplicitAppDataPathProvider(paths),
            mediaToolRootOverride, SqliteOpenMode.ReadWrite, managedLease);
        if (managedLease is IManagedSpaceOperations operations)
        {
            services.Replace(
                ServiceDescriptor.Singleton<
                    IUserDataProtectionRestoreOperationFactory>(
                    new ManagedUserDataProtectionRestoreOperationFactory(
                        operations)));
            services.Replace(
                ServiceDescriptor.Describe(
                    typeof(IUserDataProtectionBackupOperationFactory),
                    provider =>
                        new ManagedUserDataProtectionBackupOperationFactory(
                            operations,
                            provider.GetRequiredService<
                                Win32RootIdentityResolver>()),
                    ServiceLifetime.Singleton));
            AddMediaSoftwareImportInfrastructure(
                services,
                managedLease);
            AddMediaSoftwareLaunchInfrastructure(
                services,
                managedLease);
        }

        services.AddSingleton<IDirectorySettingsBoundary>(provider =>
            new ManagedSpaceDirectorySettingsBoundary(managedLease,
                provider.GetRequiredService<IRootIdentityProbe>()));
        services.RemoveAll<IDirectorySettingsStore>();
        services.AddSingleton<IDirectorySettingsStore>(provider =>
            new ManagedDirectorySettingsStore(
                new EfDirectorySettingsStore(provider.GetRequiredService<IDbContextFactory<MediaDesktopDbContext>>()),
                provider.GetRequiredService<IDirectorySettingsBoundary>()));
        AddMediaAudioInfrastructure(services, managedLease);
        return services;
    }

    /// <summary>
    /// Registers only the relocation-maintenance backend for an independently
    /// owned App-root provider. The caller must retain the exact selected
    /// coordinator and its namespace/guard lifetime through maintenance close.
    /// This method performs no path, directory, registry or database I/O.
    /// </summary>
    public static IServiceCollection
        AddMediaManagedSpaceRelocationInfrastructure(
            this IServiceCollection services,
            JsonRootClaimCoordinator selectedCoordinator)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(selectedCoordinator);

        var stagedValidator = new SqliteStagedBackupValidator();
        var pathRebaser = new SqliteUserDataRestorePathRebaser();
        services.TryAddSingleton(stagedValidator);
        services.TryAddSingleton<IUserDataRestorePathRebaser>(pathRebaser);
        services.TryAddSingleton<IUserDataRelocationDatabaseRebinder>(
            new SqliteUserDataRelocationDatabaseRebinder(pathRebaser));
        services.TryAddSingleton<IUserDataRelocationDatabaseSnapshotter>(
            new SqliteUserDataRelocationDatabaseSnapshotter(
                stagedValidator));
        services.TryAddSingleton<
            IUserDataRelocationRecoveryDatabaseVerifier>(
            new SqliteUserDataRelocationRecoveryDatabaseVerifier(
                stagedValidator,
                pathRebaser));
        services.TryAddSingleton<IAudioRelocationTargetBinder,
            SqliteAudioRelocationTargetBinder>();
        services.TryAddSingleton<IManagedSpaceRelocationRecoveryCatalog>(
            new ManagedSpaceRelocationRecoveryCatalog(
                selectedCoordinator));
        services.TryAddSingleton<IManagedSpaceRelocationRecoveryFactory>(
            provider =>
                new ManagedSpaceRelocationRecoveryFactory(
                    selectedCoordinator,
                    provider.GetRequiredService<
                        IUserDataRelocationRecoveryDatabaseVerifier>()));
        services.TryAddSingleton<IManagedSpaceRelocationMaintenanceFactory>(
            new ManagedSpaceRelocationMaintenanceFactory(
                selectedCoordinator));
        return services;
    }

    private static void AddMediaAudioInfrastructure(
        IServiceCollection services,
        IRootClaimLease? managedLease)
    {
        services.TryAddSingleton<IAudioSourceAccessFactory>(provider =>
        {
            JsonRootClaimCoordinator coordinator =
                provider.GetService<JsonRootClaimCoordinator>()
                ?? throw new InvalidOperationException(
                    "audio.actual_space_coordinator_required");
            return new AudioSourceAccessFactory(
                provider.GetRequiredService<
                    IDbContextFactory<MediaDesktopDbContext>>(),
                provider.GetRequiredService<IAppDataPathProvider>()
                    .GetPaths(),
                provider.GetRequiredService<DirectorySettingsService>(),
                coordinator,
                managedLease
                    ?? provider.GetService<IRootClaimLease>(),
                provider.GetService<ILegacyWriterSession>(),
                provider.GetService<IRootIdentityProbe>(),
                provider.GetRequiredService<
                    LibraryLifecycleContentUseRegistry>());
        });
        services.TryAddSingleton<IAudioQueueProgressStoreFactory,
            AudioQueueProgressStoreFactory>();
    }

    private static void AddMediaSoftwareImportInfrastructure(
        IServiceCollection services,
        IRootClaimLease managedLease)
    {
        if (managedLease is not IManagedSpaceOperations) return;

        services.TryAddSingleton<
            ISoftwarePackageInspector,
            SoftwarePackageInspector>();
        services.TryAddSingleton<
            ISoftwarePackageStager,
            SoftwarePackageStager>();
        services.TryAddSingleton<ISoftwareSourceCleanupStore>(
            provider => provider.GetRequiredService<
                EfSoftwareImportStore>());
        services.TryAddSingleton<
            ISoftwareSourceCleanupService,
            SoftwareSourceCleanupService>();
        services.TryAddSingleton<
            ISoftwareImportPublisher>(
            provider =>
                new SoftwareImportPublisher(
                    provider.GetRequiredService<
                        JsonRootClaimCoordinator>()));
        services.TryAddSingleton<
            ISoftwarePackageImportService>(
            provider =>
                // Host-lifetime owner: views must join their current task and
                // must not dispose this shared service when a dialog closes.
                new SoftwarePackageImportService(
                    provider.GetRequiredService<
                        ISoftwareImportStore>(),
                    provider.GetRequiredService<
                        ISoftwarePackageStager>(),
                    provider.GetRequiredService<
                        ISoftwareImportPublisher>(),
                    managedLease));
    }

    private static void AddMediaSoftwareLaunchInfrastructure(
        IServiceCollection services,
        IRootClaimLease managedLease)
    {
        if (managedLease is not IManagedSpaceOperations) return;

        services.TryAddSingleton<
            ISoftwareLaunchChoiceReader,
            SoftwareLaunchChoiceReader>();
        services.TryAddSingleton<ManagedSoftwareLaunchHostUseFactory>(
            provider =>
                new ManagedSoftwareLaunchHostUseFactory(
                    provider.GetRequiredService<
                        JsonRootClaimCoordinator>()));
        services.TryAddSingleton<ISoftwareLaunchHostUseFactory>(provider =>
            provider.GetRequiredService<
                ManagedSoftwareLaunchHostUseFactory>());
        services.TryAddSingleton<
            ISoftwareLaunchNativeProcessFactory,
            WindowsSoftwareLaunchProcessFactory>();
        services.TryAddSingleton<ISoftwareLaunchService>(provider =>
        {
            var producer = new SoftwareLaunchProducer(
                provider.GetRequiredService<
                    ISoftwareLaunchCatalogReader>(),
                provider.GetRequiredService<
                    ISoftwareLaunchAdmissionGate>(),
                provider.GetRequiredService<
                    ISoftwareLaunchHostUseFactory>(),
                provider.GetRequiredService<
                    ISoftwareLaunchLedgerStore>(),
                provider.GetRequiredService<
                    ISoftwareLaunchNativeProcessFactory>(),
                provider.GetRequiredService<TimeProvider>());
            return new SoftwareLaunchService(
                new ManagedSoftwareLaunchService(producer, managedLease));
        });
    }

    private static IServiceCollection AddMediaInfrastructureCore(
        IServiceCollection services,
        IAppDataPathProvider pathProvider,
        string? mediaToolRootOverride,
        SqliteOpenMode? databaseMode = null,
        IRootClaimLease? managedLease = null)
    {
        AppDataPaths paths = pathProvider.GetPaths();

        services.AddSingleton<IAppDataPathProvider>(pathProvider);
        services.AddDbContextFactory<MediaDesktopDbContext>(options =>
        {
            var connection = new SqliteConnectionStringBuilder
            {
                DataSource = paths.DatabasePath,
                Pooling = false
            };
            if (databaseMode is { } mode)
            {
                connection.Mode = mode;
            }
            options.UseSqlite(connection.ToString());
        });
        services.TryAddSingleton<
            ISoftwareLaunchCatalogReader,
            EfSoftwareLaunchCatalogReader>();
        services.TryAddSingleton<LibraryLifecycleContentUseRegistry>();
        services.TryAddSingleton<ILibraryLifecycleHostGrantFactory>(provider =>
            new CurrentHostLibraryLifecycleGrantFactory(
                provider.GetRequiredService<
                    IDbContextFactory<MediaDesktopDbContext>>(),
                paths,
                provider.GetRequiredService<IDirectorySettingsStore>(),
                provider.GetRequiredService<JsonRootClaimCoordinator>(),
                provider.GetRequiredService<
                    LibraryLifecycleContentUseRegistry>(),
                managedLease,
                provider.GetService<ILegacyWriterSession>()));
        services.TryAddSingleton<IIngestLifecycleUseGate,
            IngestLifecycleUseGate>();
        services.TryAddSingleton<ILibraryLifecycleStore>(provider =>
            new EfLibraryLifecycleStore(
                provider.GetRequiredService<
                    ILibraryLifecycleHostGrantFactory>(),
                provider.GetRequiredService<
                    IDbContextFactory<MediaDesktopDbContext>>(),
                provider.GetRequiredService<
                    DirectoryComicSourceReader>(),
                provider.GetRequiredService<
                    ISoftwareLaunchAdmissionGate>()));
        services.TryAddSingleton<ILibraryLifecycleHistoryStore>(provider =>
            (ILibraryLifecycleHistoryStore)provider.GetRequiredService<
                ILibraryLifecycleStore>());
        services.TryAddSingleton<EfSoftwareLaunchLedgerStore>();
        services.TryAddSingleton<ISoftwareLaunchLedgerReader>(provider =>
            provider.GetRequiredService<EfSoftwareLaunchLedgerStore>());
        services.TryAddSingleton<ISoftwareLaunchHistoryReader>(provider =>
            provider.GetRequiredService<EfSoftwareLaunchLedgerStore>());
        services.TryAddSingleton<ISoftwareLaunchLedgerStore>(provider =>
            provider.GetRequiredService<EfSoftwareLaunchLedgerStore>());
        services.TryAddSingleton<SoftwareLaunchAdmissionCoordinator>();
        services.TryAddSingleton<ISoftwareLaunchAdmissionGate>(provider =>
            provider.GetRequiredService<
                SoftwareLaunchAdmissionCoordinator>());
        services.TryAddSingleton<ILibraryLifecycleService>(provider =>
            new LibraryLifecycleService(
                provider.GetRequiredService<
                    ILibraryLifecycleStore>(),
                provider.GetRequiredService<
                    ISoftwareLaunchLedgerReader>()));
        services.TryAddSingleton<ILibraryLifecycleHistoryService>(provider =>
            (ILibraryLifecycleHistoryService)provider.GetRequiredService<
                ILibraryLifecycleService>());
        services.AddSingleton<IDirectorySettingsStore, EfDirectorySettingsStore>();
        if (services.Any(descriptor =>
                descriptor.ServiceType
                    == typeof(ILegacyWriterSession)))
        {
            services.TryAddSingleton<
                ICurrentLibraryRootRoleBinder>(
                provider =>
                {
                    ILegacyWriterSession session =
                        provider.GetRequiredService<
                            ILegacyWriterSession>();
                    ICurrentLibraryRootRoleBinder roleBinder = session
                        as ICurrentLibraryRootRoleBinder
                        ?? throw new InvalidOperationException(
                            "legacy_library_role_binder_required");
                    return new BorrowedCurrentLibraryRootRoleBinder(
                        roleBinder);
                });
        }
        services.AddSingleton<IDirectoryProbe, LocalDirectoryProbe>();
        services.AddSingleton<IInboxFileCatalog, LocalInboxFileCatalog>();
        services.AddSingleton<IInboxScanStore, EfInboxScanStore>();
        services.AddSingleton<IInboxQueryStore, EfInboxQueryStore>();
        services.AddSingleton<IInboxSelectionStore, EfInboxSelectionStore>();
        services.AddSingleton<ICbzArchiveReader>(_ => new CbzArchiveReader());
        services.AddSingleton<DirectoryComicSourceReader>();
        services.AddSingleton<IStorageUsageTargetProvider>(provider =>
        {
            var readOnlySettings =
                new ReadOnlyDirectorySettingsSnapshotStore(
                    provider.GetRequiredService<
                        IReadOnlyDiagnosticDbContextFactory>());
            IDirectorySettingsStore settings = readOnlySettings;
            IDirectorySettingsBoundary? boundary =
                provider.GetService<IDirectorySettingsBoundary>();
            if (boundary is not null)
            {
                settings = new ManagedDirectorySettingsStore(
                    readOnlySettings,
                    boundary);
            }

            return new CurrentHostStorageUsageTargetProvider(
                provider.GetRequiredService<IAppDataPathProvider>(),
                settings,
                provider.GetService<IRootClaimLease>());
        });
        services.AddSingleton<IStorageUsageProbe, FileSystemStorageUsageProbe>();
        services.AddSingleton<EfPreprocessingHistoryQueryStore>();
        services.AddSingleton<IPreprocessingHistoryQueryStore>(provider =>
            provider.GetRequiredService<EfPreprocessingHistoryQueryStore>());
        services.AddSingleton<EfRecentSoftwareImportService>();
        services.AddSingleton<IRecentSoftwareImportService>(provider =>
            provider.GetRequiredService<
                EfRecentSoftwareImportService>());
        services.AddSingleton<IRecentSoftwareImportPageService>(provider =>
            provider.GetRequiredService<
                EfRecentSoftwareImportService>());
        services.AddSingleton<IRecentSoftwareImportLookupService>(provider =>
            provider.GetRequiredService<
                EfRecentSoftwareImportService>());
        services.AddSingleton<
            IPreprocessingHistoryOutputLocator>(
            provider => new EfPreprocessingHistoryOutputLocationStore(
                provider.GetRequiredService<
                    IReadOnlyDiagnosticDbContextFactory>(),
                provider.GetService<IDirectorySettingsBoundary>()));
        services.TryAddSingleton<Win32RootIdentityResolver>();
        services.TryAddSingleton<ISpaceRootIdentityResolver>(provider =>
            provider.GetRequiredService<Win32RootIdentityResolver>());
        services.TryAddSingleton<IRootIdentityProbe>(provider =>
            provider.GetRequiredService<Win32RootIdentityResolver>());
        services.TryAddSingleton<IUserDataBackupService,
            SqliteUserDataBackupService>();
        services.TryAddSingleton<IUserDataRestorePathRebaser,
            SqliteUserDataRestorePathRebaser>();
        services.TryAddSingleton<IUserDataRelocationDatabaseRebinder,
            SqliteUserDataRelocationDatabaseRebinder>();
        services.TryAddSingleton<IUserDataRelocationDatabaseSnapshotter,
            SqliteUserDataRelocationDatabaseSnapshotter>();
        services.TryAddSingleton<
            IUserDataRelocationRecoveryDatabaseVerifier,
            SqliteUserDataRelocationRecoveryDatabaseVerifier>();
        services.TryAddSingleton<IAudioRelocationTargetBinder,
            SqliteAudioRelocationTargetBinder>();
        services.TryAddSingleton<IUserDataBackupOriginalCandidateStore,
            EfUserDataBackupOriginalCandidateStore>();
        services.TryAddSingleton<SqliteStagedBackupValidator>();
        services.TryAddSingleton<IUserDataRestoreSanitizer,
            SqliteStagedRestoreSanitizer>();
        services.TryAddSingleton<IUserDataRestoreStager,
            UserDataRestoreStager>();
        services.TryAddSingleton<IUserDataProtectionRestoreOperationFactory>(
            provider =>
            {
                ILegacyWriterSession? legacySession =
                    provider.GetService<ILegacyWriterSession>();
                return legacySession is null
                    ? new UnavailableUserDataProtectionRestoreOperationFactory(
                        UserDataProtectionRestoreErrorCode
                            .OperationSessionUnavailable)
                    : new LegacyUserDataProtectionRestoreOperationFactory(
                        legacySession);
            });
        services.TryAddSingleton<IUserDataProtectionBackupOperationFactory>(
            provider =>
            {
                ILegacyWriterSession? legacySession =
                    provider.GetService<ILegacyWriterSession>();
                return legacySession is null
                    ? new UnavailableUserDataProtectionBackupOperationFactory(
                        UserDataProtectionBackupErrorCode
                            .OperationSessionUnavailable)
                    : new LegacyUserDataProtectionBackupOperationFactory(
                        legacySession,
                        provider.GetRequiredService<
                            ISpaceRootIdentityResolver>());
            });
        services.AddSingleton<
            IComicReadingServiceFactory,
            EfComicReadingServiceFactory>();
        services.AddSingleton<
            IComicReadingProgressQuery,
            EfComicReadingProgressQuery>();
        services.AddSingleton<EfIngestStore>();
        services.AddSingleton<IIngestStore>(provider =>
            provider.GetRequiredService<EfIngestStore>());
        services.AddSingleton<IExplicitComicFolderImportStore>(provider =>
            provider.GetRequiredService<EfIngestStore>());
        services.AddSingleton<IIngestCleanupWorkStore>(provider =>
            provider.GetRequiredService<EfIngestStore>());
        services.AddSingleton<IRecoveryLocationResolver,
            EfRecoveryLocationResolver>();
        services.AddSingleton<IConflictCaseStore, EfConflictCaseStore>();
        services.AddSingleton<IProcessingStore, EfProcessingStore>();
        services.AddSingleton<EfTaxonomyStore>();
        services.AddSingleton<ITaxonomyStore>(provider =>
            provider.GetRequiredService<EfTaxonomyStore>());
        services.AddSingleton<ITaxonomyLookup>(provider =>
            provider.GetRequiredService<EfTaxonomyStore>());
        services.AddSingleton<ITaxonomyManagementQueryStore,
            EfTaxonomyManagementQueryStore>();
        services.AddSingleton<EfTaxonomyMaintenanceStore>();
        services.AddSingleton<ITaxonomyMaintenanceStore>(provider =>
            provider.GetRequiredService<EfTaxonomyMaintenanceStore>());
        services.AddSingleton<IMetadataStore, EfMetadataStore>();
        services.AddSingleton<ISavedViewStore, EfSavedViewStore>();
        services.AddSingleton<IAudioMetadataStore, EfAudioMetadataStore>();
        services.AddSingleton<IBatchMetadataStore, EfBatchMetadataStore>();
        services.AddSingleton<ILibraryAvailabilityProbe>(provider =>
            new LocalLibraryAvailabilityProbe(
                provider.GetRequiredService<
                    IDbContextFactory<MediaDesktopDbContext>>()));
        services.AddSingleton<ILibraryPathIdentityComparer,
            Win32LibraryPathIdentityComparer>();
        services.AddSingleton<ILibraryMissingRecordComicVolumeProbe,
            EfLibraryMissingRecordComicVolumeProbe>();
        services.AddSingleton<IEBookReaderFileVerifier,
            Win32EBookReaderFileVerifier>();
        services.AddSingleton<EfEBookReaderBookmarkStore>();
        services.AddSingleton<IEBookReaderBookmarkStore>(provider =>
            provider.GetRequiredService<
                EfEBookReaderBookmarkStore>());
        services.AddSingleton<IEBookReaderBookmarkSearch>(provider =>
            provider.GetRequiredService<
                EfEBookReaderBookmarkStore>());
        services.AddSingleton<IEBookReaderProgressStore,
            EfEBookReaderProgressStore>();
        services.AddSingleton<IEBookReadingProgressQuery,
            EfEBookReadingProgressQuery>();
        services.AddSingleton<ILibraryStorageRootProvider>(provider =>
            new CurrentHostLibraryStorageRootProvider(
                provider.GetRequiredService<IDirectorySettingsStore>(),
                managedLease
                    ?? provider.GetService<IRootClaimLease>()));
        services.AddSingleton<ILibraryQueryStore, EfLibraryQueryStore>();
        services.AddSingleton<ILibraryPagedQueryStore>(provider =>
            (ILibraryPagedQueryStore)provider
                .GetRequiredService<ILibraryQueryStore>());
        services.AddSingleton<EfLibraryFavoriteStore>();
        services.AddSingleton<ILibraryFavoriteStore>(provider =>
            provider.GetRequiredService<EfLibraryFavoriteStore>());
        services.AddSingleton<EfLibraryMissingRecordStore>();
        services.AddSingleton<ILibraryMissingRecordStore>(provider =>
            provider.GetRequiredService<EfLibraryMissingRecordStore>());
        services.AddSingleton<ILibraryMissingRecordReassociationStore>(
            provider =>
                provider.GetRequiredService<EfLibraryMissingRecordStore>());
        services.AddSingleton<EfSoftwareImportStore>();
        services.AddSingleton<ISoftwareImportStore>(provider =>
            provider.GetRequiredService<EfSoftwareImportStore>());
        services.AddSingleton<ILibrarySortPreferenceStore,
            EfLibrarySortPreferenceStore>();
        services.AddSingleton<INamingPresetStore, EfNamingPresetStore>();
        services.AddSingleton<ILibraryBatchEditStore,
            EfLibraryBatchEditStore>();
        services.AddSingleton<IPreviewPathStore, EfPreviewPathStore>();
        services.AddSingleton<IFileHasher, Sha256FileHasher>();
        services.AddSingleton<ControlledMediaStorage>();
        services.AddSingleton<IControlledMediaStorage>(
            provider => provider.GetRequiredService<ControlledMediaStorage>());
        services.AddSingleton<IComicSourceStorage>(
            provider => provider.GetRequiredService<ControlledMediaStorage>());
        services.AddSingleton<ComicDirectoryStager>(provider =>
        {
            DirectoryComicSourceReader reader =
                provider.GetRequiredService<DirectoryComicSourceReader>();
            IManagedSpaceOperations? managed =
                provider.GetService<IManagedSpaceOperations>();
            if (managed is not null)
                return ComicDirectoryStager.ForManaged(managed, reader);
            ILegacySpaceOperations? legacy =
                provider.GetService<ILegacyWriterSession>()
                as ILegacySpaceOperations;
            if (legacy is not null)
                return ComicDirectoryStager.ForLegacy(legacy, reader);
            throw new InvalidOperationException(
                "explicit_import.space_operations_owner_required");
        });
        services.AddSingleton<
            IExplicitComicFolderImportService,
            ExplicitComicFolderImportService>();
        services.AddSingleton<IProcessingWorkspace, ControlledProcessingWorkspace>();
        services.AddSingleton<IProcessingFileVerifier, ProcessingFileVerifier>();
        services.AddSingleton(new MediaToolOptions(
            mediaToolRootOverride
            ?? Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg")));
        services.AddSingleton<BundledMediaToolLocator>();
        services.AddSingleton<IMediaTool, FfmpegMediaTool>();
        services.AddSingleton<IVolumeSpaceReader, WindowsVolumeSpaceReader>();
        services.AddSingleton<IReadOnlyDiagnosticDbContextFactory,
            ReadOnlyDiagnosticDbContextFactory>();
        services.AddSingleton<IDatabaseDiagnosticReader,
            EfDatabaseDiagnosticReader>();
        services.AddSingleton<IControlledProcessRunner, ControlledProcessRunner>();
        services.AddSingleton<IExecutableVersionReader,
            ControlledExecutableVersionReader>();
        services.AddSingleton<IBackgroundWorkSummaryStore,
            EfBackgroundWorkSummaryStore>();
        services.AddSingleton(RuntimeDiagnosticOptions.FromAssembly(
            AppContext.BaseDirectory,
            Assembly.GetEntryAssembly() ?? typeof(DependencyInjection).Assembly));
        services.AddSingleton<ISystemDiagnosticProbe,
            FolderAndDiskDiagnosticProbe>();
        services.AddSingleton<ISystemDiagnosticProbe, DatabaseDiagnosticProbe>();
        services.AddSingleton<ISystemDiagnosticProbe,
            ProcessingToolDiagnosticProbe>();
        services.AddSingleton<ISystemDiagnosticProbe,
            BackgroundWorkDiagnosticProbe>();
        services.AddSingleton<ISystemDiagnosticProbe,
            RuntimeAndLogDiagnosticProbe>();
        services.AddSingleton<IScanPreferencesStore, EfScanPreferencesStore>();
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<IApplicationLifetimeToken, HostApplicationLifetimeToken>();
        services.AddHostedService<CandidateStabilityWorker>();
        services.AddHostedService<AutomaticInboxScanWorker>();
        services.AddHostedService<ProcessingQueueWorker>();
        services.AddHostedService<IngestCleanupWorker>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();
        return services;
    }

    private sealed class BorrowedCurrentLibraryRootRoleBinder(
        ICurrentLibraryRootRoleBinder inner)
        : ICurrentLibraryRootRoleBinder
    {
        public ValueTask BindCurrentLibraryRootAsync(
            string configuredLibraryDirectory,
            CancellationToken cancellationToken) =>
            inner.BindCurrentLibraryRootAsync(
                configuredLibraryDirectory,
                cancellationToken);
    }
}
