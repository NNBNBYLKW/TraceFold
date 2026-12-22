using Microsoft.Extensions.DependencyInjection;
using TraceFold.Media.Application.Activity;
using TraceFold.Media.Application.Diagnostics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Application.SavedViews;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.StorageUsage;
using TraceFold.Media.Application.Startup;

namespace TraceFold.Media.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddMediaApplication(
        this IServiceCollection services)
    {
        services.AddSingleton(SystemDiagnosticsOptions.Production);
        services.AddSingleton<DiagnosticSummaryFormatter>();
        services.AddSingleton<IDiagnosticSummaryFormatter>(provider =>
            provider.GetRequiredService<DiagnosticSummaryFormatter>());
        services.AddSingleton<SystemDiagnosticsService>();
        services.AddSingleton<ISystemDiagnosticsService>(provider =>
            provider.GetRequiredService<SystemDiagnosticsService>());
        services.AddSingleton<DirectorySettingsService>();
        services.AddSingleton<IStartupCoordinator, StartupCoordinator>();
        services.AddSingleton<CandidateGroupingService>();
        services.AddSingleton<IInboxGroupingRule, Mp4M4aGroupingRule>();
        services.AddSingleton<IInboxGroupingRule, DirectMediaGroupingRule>();
        services.AddSingleton<InboxExclusiveWorkGate>();
        services.AddSingleton<IInboxExclusiveWorkGate>(provider =>
            provider.GetRequiredService<InboxExclusiveWorkGate>());
        services.AddSingleton<ScanInboxService>();
        services.AddSingleton<IInboxScanner>(provider =>
            provider.GetRequiredService<ScanInboxService>());
        services.AddSingleton<RefreshScheduleNotifier>();
        services.AddSingleton<IRefreshScheduleNotifier>(provider =>
            provider.GetRequiredService<RefreshScheduleNotifier>());
        services.AddSingleton<ScanPreferencesService>();
        services.AddSingleton<InboxQueryService>();
        services.AddSingleton<IInboxQueryService>(provider =>
            provider.GetRequiredService<InboxQueryService>());
        services.AddSingleton<IInboxBatchSummaryService, InboxBatchSummaryService>();
        services.AddSingleton<IScanPreferencesService>(provider =>
            provider.GetRequiredService<ScanPreferencesService>());
        services.AddSingleton<MetadataEditorService>();
        services.AddSingleton<IMetadataEditorService>(provider =>
            provider.GetRequiredService<MetadataEditorService>());
        services.AddSingleton<IBatchMetadataService, BatchMetadataService>();
        services.AddSingleton<TaxonomyService>();
        services.AddSingleton<ITaxonomySearchService>(provider =>
            provider.GetRequiredService<TaxonomyService>());
        services.AddSingleton<ITaxonomyService>(provider =>
            provider.GetRequiredService<TaxonomyService>());
        services.AddSingleton<TaxonomyManagementQueryService>();
        services.AddSingleton<ITaxonomyManagementQueryService>(provider =>
            provider.GetRequiredService<TaxonomyManagementQueryService>());
        services.AddSingleton<TaxonomyMaintenanceService>();
        services.AddSingleton<ITaxonomyMaintenanceService>(provider =>
            provider.GetRequiredService<TaxonomyMaintenanceService>());
        services.AddSingleton<LibraryQueryService>();
        services.AddSingleton<ILibraryQueryService>(provider =>
            provider.GetRequiredService<LibraryQueryService>());
        services.AddSingleton<LibraryPagedQueryService>();
        services.AddSingleton<ILibraryPagedQueryService>(provider =>
            provider.GetRequiredService<LibraryPagedQueryService>());
        services.AddSingleton<LibraryFavoriteService>();
        services.AddSingleton<ILibraryFavoriteService>(provider =>
            provider.GetRequiredService<LibraryFavoriteService>());
        services.AddSingleton<UnifiedSearchLimits>();
        services.AddSingleton<UnifiedSearchService>();
        services.AddSingleton<IUnifiedSearchService>(provider =>
            provider.GetRequiredService<UnifiedSearchService>());
        services.AddSingleton<SavedViewService>();
        services.AddSingleton<ISavedViewService>(provider =>
            provider.GetRequiredService<SavedViewService>());
        services.AddSingleton<CurrentActivityLimits>();
        services.AddSingleton<CurrentActivityService>();
        services.AddSingleton<ICurrentActivityService>(provider =>
            provider.GetRequiredService<CurrentActivityService>());
        services.AddSingleton<PreprocessingHistoryService>();
        services.AddSingleton<IPreprocessingHistoryService>(provider =>
            provider.GetRequiredService<PreprocessingHistoryService>());
        services.AddSingleton<StorageUsageBudget>();
        services.AddSingleton<StorageUsageService>();
        services.AddSingleton<IStorageUsageService>(provider =>
            provider.GetRequiredService<StorageUsageService>());
        services.AddSingleton<ILibraryMissingRecordService,
            LibraryMissingRecordService>();
        services.AddSingleton<ILibraryMissingRecordComparisonService,
            LibraryMissingRecordComparisonService>();
        services.AddSingleton<ILibraryMissingRecordReassociationService,
            LibraryMissingRecordReassociationService>();
        services.AddSingleton<LibrarySortPreferenceService>(provider =>
            new LibrarySortPreferenceService(
                provider.GetRequiredService<ILibrarySortPreferenceStore>()));
        services.AddSingleton<ILibrarySortPreferenceService>(provider =>
            provider.GetRequiredService<LibrarySortPreferenceService>());
        services.AddSingleton<NamingRuleEngine>();
        services.AddSingleton<INamingRuleEngine>(provider =>
            provider.GetRequiredService<NamingRuleEngine>());
        services.AddSingleton<ILibraryBatchPreviewService,
            LibraryBatchPreviewService>();
        services.AddSingleton<LibraryActivityNotifier>();
        services.AddSingleton<ILibraryActivityNotifier>(provider =>
            provider.GetRequiredService<LibraryActivityNotifier>());
        services.AddSingleton<LibraryBatchEditorService>();
        services.AddSingleton<ILibraryBatchEditorService>(provider =>
            provider.GetRequiredService<LibraryBatchEditorService>());
        services.AddSingleton<NamingPresetService>();
        services.AddSingleton<INamingPresetService>(provider =>
            provider.GetRequiredService<NamingPresetService>());
        services.AddSingleton<MediaPreviewResolver>();
        services.AddSingleton<IMediaPreviewResolver>(provider =>
            provider.GetRequiredService<MediaPreviewResolver>());
        services.AddSingleton<IEBookReaderService, EBookReaderService>();
        services.AddSingleton<
            IEBookReaderBookmarkSelectionPreviewService>(provider =>
            (IEBookReaderBookmarkSelectionPreviewService)
                provider.GetRequiredService<IEBookReaderService>());
        services.AddSingleton<IMediaProcessor, Mp4M4aMergeProcessor>();
        services.AddSingleton<IMediaProcessorRegistry, MediaProcessorRegistry>();
        services.AddSingleton<IProcessingPlanner, ProcessingPlanner>();
        services.AddSingleton<IProcessingQueueSignal, ProcessingQueueSignal>();
        services.AddSingleton<IProcessingExecutionController,
            ProcessingExecutionController>();
        services.AddSingleton<ProcessingProgressBuffer>();
        services.AddSingleton<ProcessingCommandService>();
        services.AddSingleton<IProcessingCommandService>(provider =>
            provider.GetRequiredService<ProcessingCommandService>());
        services.AddSingleton<IProcessingHistoryRetryCommand>(provider =>
            provider.GetRequiredService<ProcessingCommandService>());
        services.AddSingleton<IBatchProcessingService, BatchProcessingService>();
        services.AddSingleton<IProcessingInvalidationService,
            ProcessingInvalidationService>();
        services.AddSingleton<IProcessingJobExecutor, ProcessingJobExecutor>();
        services.AddSingleton<IProcessingRecoveryService, ProcessingRecoveryService>();
        services.AddSingleton<IProcessingDiagnosticsService,
            ProcessingDiagnosticsService>();
        services.AddSingleton<IIngestInputResolver, IngestInputResolver>();
        services.AddSingleton<IIngestFaultInjector, NoOpIngestFaultInjector>();
        services.AddSingleton<IIngestCleanupSignal, IngestCleanupSignal>();
        services.AddSingleton<IIngestCleanupService, IngestCleanupService>();
        services.AddSingleton<IConflictDetectionService,
            ConflictDetectionService>();
        services.AddSingleton<IConflictQueryService, ConflictQueryService>();
        services.AddSingleton<IIngestExecutionService, IngestExecutionService>();
        services.AddSingleton<IConflictResolutionService,
            ConflictResolutionService>();
        services.AddSingleton<IngestService>();
        services.AddSingleton<IIngestService>(provider =>
            provider.GetRequiredService<IngestService>());
        services.AddSingleton<IBatchIngestService, BatchIngestService>();
        services.AddSingleton<IngestRecoveryService>();
        services.AddSingleton<IIngestRecoveryService>(provider =>
            provider.GetRequiredService<IngestRecoveryService>());
        services.AddSingleton<IMediaOperationCoordinator, MediaOperationCoordinator>();
        services.AddSingleton<IMediaOperationDrainObserver>(provider =>
            (IMediaOperationDrainObserver)provider
                .GetRequiredService<IMediaOperationCoordinator>());
        services.AddSingleton<IMediaRuntimeGate, MediaRuntimeGate>();
        services.AddSingleton<IInboxActivityNotifier, InboxActivityNotifier>();
        services.AddSingleton<ManagedSpaceMigrationService>();
        services.AddSingleton<IManagedSpaceMigrationService>(provider =>
            provider.GetRequiredService<ManagedSpaceMigrationService>());
        services.AddSingleton<ManagedSpaceMigrationRecoveryService>();
        services.AddSingleton<IManagedSpaceMigrationRecoveryService>(provider =>
            provider.GetRequiredService<ManagedSpaceMigrationRecoveryService>());
        return services;
    }
}
