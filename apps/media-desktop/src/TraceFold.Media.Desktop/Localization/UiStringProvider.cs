using System.Text;
using Microsoft.Windows.ApplicationModel.Resources;

namespace TraceFold.Media.Desktop.Localization;

public static class UiTextKey
{
    public const string DataSpacesTabTitle = "DataSpacesTabTitle";
    public const string DataSpacesTabAutomationName =
        "DataSpacesTabAutomationName";
    public const string DataSpacesHeading = "DataSpacesHeading";
    public const string DataSpacesDescription = "DataSpacesDescription";
    public const string DataSpacesCurrentHeading = "DataSpacesCurrentHeading";
    public const string DataSpacesCurrentNameLabel =
        "DataSpacesCurrentNameLabel";
    public const string DataSpacesCurrentIdLabel = "DataSpacesCurrentIdLabel";
    public const string DataSpacesCurrentRootLabel =
        "DataSpacesCurrentRootLabel";
    public const string DataSpacesCurrentDatabaseLabel =
        "DataSpacesCurrentDatabaseLabel";
    public const string DataSpacesCurrentLogsLabel =
        "DataSpacesCurrentLogsLabel";
    public const string DataSpacesCurrentWorkLabel =
        "DataSpacesCurrentWorkLabel";
    public const string DataSpacesLegacyName = "DataSpacesLegacyName";
    public const string DataSpacesUnassigned = "DataSpacesUnassigned";
    public const string DataSpacesRefreshCatalog = "DataSpacesRefreshCatalog";
    public const string DataSpacesCatalogHeading = "DataSpacesCatalogHeading";
    public const string DataSpacesCatalogDescription =
        "DataSpacesCatalogDescription";
    public const string DataSpacesCatalogEmpty = "DataSpacesCatalogEmpty";
    public const string DataSpacesCatalogLoadedFormat =
        "DataSpacesCatalogLoadedFormat";
    public const string DataSpacesCatalogLoadFailedFormat =
        "DataSpacesCatalogLoadFailedFormat";
    public const string DataSpacesNamespaceHealthy =
        "DataSpacesNamespaceHealthy";
    public const string DataSpacesNamespaceMissing =
        "DataSpacesNamespaceMissing";
    public const string DataSpacesNamespaceNotInitialized =
        "DataSpacesNamespaceNotInitialized";
    public const string DataSpacesNamespaceIncomplete =
        "DataSpacesNamespaceIncomplete";
    public const string DataSpacesNamespaceCorrupt =
        "DataSpacesNamespaceCorrupt";
    public const string DataSpacesNamespaceUnsupported =
        "DataSpacesNamespaceUnsupported";
    public const string DataSpacesNamespaceChanged =
        "DataSpacesNamespaceChanged";
    public const string DataSpacesNamespaceUnknown =
        "DataSpacesNamespaceUnknown";
    public const string DataSpacesIntentRequiredFormat = "DataSpacesIntentRequiredFormat";
    public const string DataSpacesCreateRefreshRequired = "DataSpacesCreateRefreshRequired";
    public const string DataSpacesNamespaceCreateBlockedFormat =
        "DataSpacesNamespaceCreateBlockedFormat";
    public const string DataSpacesEntryReady = "DataSpacesEntryReady";
    public const string DataSpacesEntryUnavailable =
        "DataSpacesEntryUnavailable";
    public const string DataSpacesEntryUnknown = "DataSpacesEntryUnknown";
    public const string DataSpacesEntryAccessibleNameFormat =
        "DataSpacesEntryAccessibleNameFormat";
    public const string DataSpacesUnverifiedName =
        "DataSpacesUnverifiedName";
    public const string DataSpacesOpen = "DataSpacesOpen";
    public const string DataSpacesOpenRequestedFormat =
        "DataSpacesOpenRequestedFormat";
    public const string DataSpacesOpenFailedFormat =
        "DataSpacesOpenFailedFormat";
    public const string DataSpacesRename = "DataSpacesRename";
    public const string DataSpacesRenameAutomationNameFormat =
        "DataSpacesRenameAutomationNameFormat";
    public const string DataSpacesRecoverRename =
        "DataSpacesRecoverRename";
    public const string DataSpacesRecoverRenameAutomationNameFormat =
        "DataSpacesRecoverRenameAutomationNameFormat";
    public const string DataSpacesPendingRenameFormat =
        "DataSpacesPendingRenameFormat";
    public const string DataSpacesRenameSucceededFormat =
        "DataSpacesRenameSucceededFormat";
    public const string DataSpacesRenameFailedFormat =
        "DataSpacesRenameFailedFormat";
    public const string DataSpacesRenameRecoveryRequiredFormat =
        "DataSpacesRenameRecoveryRequiredFormat";
    public const string DataSpacesRenamePreviewChanged =
        "DataSpacesRenamePreviewChanged";
    public const string DataSpacesRenameRecoveryUnavailable =
        "DataSpacesRenameRecoveryUnavailable";
    public const string DataSpacesRenameRecoverySucceededFormat =
        "DataSpacesRenameRecoverySucceededFormat";
    public const string DataSpacesRenameDialogTitle =
        "DataSpacesRenameDialogTitle";
    public const string DataSpacesRenamePromptDescription =
        "DataSpacesRenamePromptDescription";
    public const string DataSpacesRenameNewNameLabel =
        "DataSpacesRenameNewNameLabel";
    public const string DataSpacesRenameNewNamePlaceholder =
        "DataSpacesRenameNewNamePlaceholder";
    public const string DataSpacesRenameNameInvalid =
        "DataSpacesRenameNameInvalid";
    public const string DataSpacesRenameReviewButton =
        "DataSpacesRenameReviewButton";
    public const string DataSpacesRenameCurrentHostLabel =
        "DataSpacesRenameCurrentHostLabel";
    public const string DataSpacesRenameTargetLabel =
        "DataSpacesRenameTargetLabel";
    public const string DataSpacesRenameFromToLabel =
        "DataSpacesRenameFromToLabel";
    public const string DataSpacesRenameOldDigestLabel =
        "DataSpacesRenameOldDigestLabel";
    public const string DataSpacesRenameNewDigestLabel =
        "DataSpacesRenameNewDigestLabel";
    public const string DataSpacesRenameOperationIdLabel =
        "DataSpacesRenameOperationIdLabel";
    public const string DataSpacesRenameConfirmationTitle =
        "DataSpacesRenameConfirmationTitle";
    public const string DataSpacesRenameConfirmationWarning =
        "DataSpacesRenameConfirmationWarning";
    public const string DataSpacesRenameConfirmButton =
        "DataSpacesRenameConfirmButton";
    public const string DataSpacesRenameRecoveryDialogTitle =
        "DataSpacesRenameRecoveryDialogTitle";
    public const string DataSpacesRenameRecoveryWarning =
        "DataSpacesRenameRecoveryWarning";
    public const string DataSpacesRenameRecoveryStateLabel =
        "DataSpacesRenameRecoveryStateLabel";
    public const string DataSpacesRenameRecoveryIntentShaLabel =
        "DataSpacesRenameRecoveryIntentShaLabel";
    public const string DataSpacesRenameRecoveryConfirmButton =
        "DataSpacesRenameRecoveryConfirmButton";
    public const string DataSpacesCheckOfflineRoot =
        "DataSpacesCheckOfflineRoot";
    public const string DataSpacesCheckOfflineRootAutomationNameFormat =
        "DataSpacesCheckOfflineRootAutomationNameFormat";
    public const string DataSpacesChooseOfflineRootTitle =
        "DataSpacesChooseOfflineRootTitle";
    public const string DataSpacesOfflineRootMatched =
        "DataSpacesOfflineRootMatched";
    public const string DataSpacesOfflineRootMismatch =
        "DataSpacesOfflineRootMismatch";
    public const string DataSpacesOfflineRootUnknown =
        "DataSpacesOfflineRootUnknown";
    public const string DataSpacesOfflineRootCancelled =
        "DataSpacesOfflineRootCancelled";
    public const string DataSpacesOfflineRootDetailsFormat =
        "DataSpacesOfflineRootDetailsFormat";
    public const string DataSpacesOfflineRootFailedFormat =
        "DataSpacesOfflineRootFailedFormat";
    public const string DataSpacesCreateHeading = "DataSpacesCreateHeading";
    public const string DataSpacesCreateDescription =
        "DataSpacesCreateDescription";
    public const string DataSpacesDisplayNameLabel =
        "DataSpacesDisplayNameLabel";
    public const string DataSpacesDisplayNamePlaceholder =
        "DataSpacesDisplayNamePlaceholder";
    public const string DataSpacesParentDirectoryLabel =
        "DataSpacesParentDirectoryLabel";
    public const string DataSpacesParentDirectoryPlaceholder =
        "DataSpacesParentDirectoryPlaceholder";
    public const string DataSpacesDirectoryNameLabel =
        "DataSpacesDirectoryNameLabel";
    public const string DataSpacesDirectoryNamePlaceholder =
        "DataSpacesDirectoryNamePlaceholder";
    public const string DataSpacesNamespaceIntentLabel =
        "DataSpacesNamespaceIntentLabel";
    public const string DataSpacesIntentExisting =
        "DataSpacesIntentExisting";
    public const string DataSpacesIntentBootstrap =
        "DataSpacesIntentBootstrap";
    public const string DataSpacesBootstrapWarning =
        "DataSpacesBootstrapWarning";
    public const string DataSpacesBootstrapConfirmLabel =
        "DataSpacesBootstrapConfirmLabel";
    public const string DataSpacesChooseFolder = "DataSpacesChooseFolder";
    public const string DataSpacesChooseCreateParentTitle =
        "DataSpacesChooseCreateParentTitle";
    public const string DataSpacesCreateButton = "DataSpacesCreateButton";
    public const string DataSpacesCreateSucceededFormat =
        "DataSpacesCreateSucceededFormat";
    public const string DataSpacesCreateFailedFormat =
        "DataSpacesCreateFailedFormat";
    public const string DataSpacesCreationFactsFormat =
        "DataSpacesCreationFactsFormat";
    public const string DataSpacesAppliedIdentityFormat =
        "DataSpacesAppliedIdentityFormat";
    public const string DataSpacesKnownOwnedPathsCountFormat =
        "DataSpacesKnownOwnedPathsCountFormat";
    public const string DataSpacesOpenCreatedSpace =
        "DataSpacesOpenCreatedSpace";
    public const string DataSpacesOperationCancelled =
        "DataSpacesOperationCancelled";
    public const string DataSpacesFolderPickFailedFormat =
        "DataSpacesFolderPickFailedFormat";
    public const string DataSpacesYes = "DataSpacesYes";
    public const string DataSpacesNo = "DataSpacesNo";
    public const string DataSpacesUnknownValue = "DataSpacesUnknownValue";
    public const string DataProtectionHeading = "DataProtectionHeading";
    public const string DataProtectionDescription =
        "DataProtectionDescription";
    public const string DataProtectionBackupHeading =
        "DataProtectionBackupHeading";
    public const string DataProtectionBackupDescription =
        "DataProtectionBackupDescription";
    public const string DataProtectionBackupIntentLabel =
        "DataProtectionBackupIntentLabel";
    public const string DataProtectionBackupRequestHeading =
        "DataProtectionBackupRequestHeading";
    public const string DataProtectionBackupRequestDescription =
        "DataProtectionBackupRequestDescription";
    public const string DataProtectionBackupRequestScopeFormat =
        "DataProtectionBackupRequestScopeFormat";
    public const string DataProtectionBackupRequestOriginalCountFormat =
        "DataProtectionBackupRequestOriginalCountFormat";
    public const string DataProtectionBackupMetadataOnly =
        "DataProtectionBackupMetadataOnly";
    public const string DataProtectionBackupSelectedOriginals =
        "DataProtectionBackupSelectedOriginals";
    public const string DataProtectionBackupDestinationParentLabel =
        "DataProtectionBackupDestinationParentLabel";
    public const string DataProtectionBackupDirectoryNameLabel =
        "DataProtectionBackupDirectoryNameLabel";
    public const string DataProtectionChooseFolder =
        "DataProtectionChooseFolder";
    public const string DataProtectionBackupSearchPlaceholder =
        "DataProtectionBackupSearchPlaceholder";
    public const string DataProtectionRefreshBackupCandidates =
        "DataProtectionRefreshBackupCandidates";
    public const string DataProtectionLoadMoreBackupCandidates =
        "DataProtectionLoadMoreBackupCandidates";
    public const string DataProtectionCandidatesPageFormat =
        "DataProtectionCandidatesPageFormat";
    public const string DataProtectionSelectedOriginalCountFormat =
        "DataProtectionSelectedOriginalCountFormat";
    public const string DataProtectionSelectedOriginalsHeading =
        "DataProtectionSelectedOriginalsHeading";
    public const string DataProtectionNoSelectedOriginals =
        "DataProtectionNoSelectedOriginals";
    public const string DataProtectionRemoveSelectedOriginal =
        "DataProtectionRemoveSelectedOriginal";
    public const string DataProtectionRemoveSelectedOriginalAccessibleNameFormat =
        "DataProtectionRemoveSelectedOriginalAccessibleNameFormat";
    public const string DataProtectionClearSelectedOriginals =
        "DataProtectionClearSelectedOriginals";
    public const string DataProtectionSelectedOriginalLimitFormat =
        "DataProtectionSelectedOriginalLimitFormat";
    public const string DataProtectionSearchChangedRefreshRequired =
        "DataProtectionSearchChangedRefreshRequired";
    public const string DataProtectionNoOriginalCandidates =
        "DataProtectionNoOriginalCandidates";
    public const string DataProtectionCreateBackup =
        "DataProtectionCreateBackup";
    public const string DataProtectionCancelBackup =
        "DataProtectionCancelBackup";
    public const string DataProtectionBackupInProgress =
        "DataProtectionBackupInProgress";
    public const string DataProtectionBackupCancelling =
        "DataProtectionBackupCancelling";
    public const string DataProtectionBackupCancelledBeforeStart =
        "DataProtectionBackupCancelledBeforeStart";
    public const string DataProtectionBackupCancelledByHost =
        "DataProtectionBackupCancelledByHost";
    public const string DataProtectionBackupCancelledBeforePublishFormat =
        "DataProtectionBackupCancelledBeforePublishFormat";
    public const string DataProtectionBackupCancelNoCompletedResult =
        "DataProtectionBackupCancelNoCompletedResult";
    public const string DataProtectionBackupCancelPublicationUnknown =
        "DataProtectionBackupCancelPublicationUnknown";
    public const string DataProtectionBackupPublishedBeforeCancel =
        "DataProtectionBackupPublishedBeforeCancel";
    public const string DataProtectionBackupCleanupFailureFormat =
        "DataProtectionBackupCleanupFailureFormat";
    public const string DataProtectionBackupCreatedFormat =
        "DataProtectionBackupCreatedFormat";
    public const string DataProtectionBackupCompletenessFormat =
        "DataProtectionBackupCompletenessFormat";
    public const string DataProtectionBackupFailedFormat =
        "DataProtectionBackupFailedFormat";
    public const string DataProtectionCandidateLoadFailedFormat =
        "DataProtectionCandidateLoadFailedFormat";
    public const string DataProtectionRestoreHeading =
        "DataProtectionRestoreHeading";
    public const string DataProtectionRestoreDescription =
        "DataProtectionRestoreDescription";
    public const string DataProtectionBackupManifestLabel =
        "DataProtectionBackupManifestLabel";
    public const string DataProtectionChooseBackupManifest =
        "DataProtectionChooseBackupManifest";
    public const string DataProtectionRestoreTargetParentLabel =
        "DataProtectionRestoreTargetParentLabel";
    public const string DataProtectionRestoreTargetDirectoryNameLabel =
        "DataProtectionRestoreTargetDirectoryNameLabel";
    public const string DataProtectionRestoreNewSpaceNameLabel =
        "DataProtectionRestoreNewSpaceNameLabel";
    public const string DataProtectionRestoreCreationModeLabel =
        "DataProtectionRestoreCreationModeLabel";
    public const string DataProtectionRestoreModeExisting =
        "DataProtectionRestoreModeExisting";
    public const string DataProtectionRestoreModeBootstrap =
        "DataProtectionRestoreModeBootstrap";
    public const string DataProtectionPrepareRestore =
        "DataProtectionPrepareRestore";
    public const string DataProtectionReviewHeading =
        "DataProtectionReviewHeading";
    public const string DataProtectionReviewOriginalsSummaryFormat =
        "DataProtectionReviewOriginalsSummaryFormat";
    public const string DataProtectionReviewSummaryFormat =
        "DataProtectionReviewSummaryFormat";
    public const string DataProtectionReviewTargetFormat =
        "DataProtectionReviewTargetFormat";
    public const string DataProtectionRestoreConfirmationLabel =
        "DataProtectionRestoreConfirmationLabel";
    public const string DataProtectionCancelRestoreReview =
        "DataProtectionCancelRestoreReview";
    public const string DataProtectionCancellingRestoreReview =
        "DataProtectionCancellingRestoreReview";
    public const string DataProtectionRestoreReviewCancelled =
        "DataProtectionRestoreReviewCancelled";
    public const string DataProtectionPreparingRestore = "DataProtectionPreparingRestore";
    public const string DataProtectionApplyingRestore = "DataProtectionApplyingRestore";
    public const string DataProtectionApplyRestore =
        "DataProtectionApplyRestore";
    public const string DataProtectionRestoreAppliedFormat =
        "DataProtectionRestoreAppliedFormat";
    public const string DataProtectionOpenRestoredSpace =
        "DataProtectionOpenRestoredSpace";
    public const string DataProtectionOpenRestoredSpaceAccessibleName =
        "DataProtectionOpenRestoredSpaceAccessibleName";
    public const string DataProtectionOpenRestoredSpaceRequestedFormat =
        "DataProtectionOpenRestoredSpaceRequestedFormat";
    public const string DataProtectionOpenRestoredSpaceFailedFormat =
        "DataProtectionOpenRestoredSpaceFailedFormat";
    public const string DataProtectionRestoreFailedFormat =
        "DataProtectionRestoreFailedFormat";
    public const string DataProtectionRestoreFailureFactsFormat =
        "DataProtectionRestoreFailureFactsFormat";
    public const string DataProtectionRestoreCleanupFailureFormat =
        "DataProtectionRestoreCleanupFailureFormat";
    public const string DataProtectionReviewInvalidated =
        "DataProtectionReviewInvalidated";
    public const string DataProtectionReviewChangedDuringApply =
        "DataProtectionReviewChangedDuringApply";
    public const string DataProtectionReviewStaleAfterPrepareFormat =
        "DataProtectionReviewStaleAfterPrepareFormat";
    public const string DataProtectionReviewReady =
        "DataProtectionReviewReady";
    public const string DataProtectionFolderPickFailedFormat =
        "DataProtectionFolderPickFailedFormat";
    public const string DataProtectionFilePickFailedFormat =
        "DataProtectionFilePickFailedFormat";
    public const string DataProtectionChooseBackupDestinationTitle =
        "DataProtectionChooseBackupDestinationTitle";
    public const string DataProtectionChooseRestoreTargetTitle =
        "DataProtectionChooseRestoreTargetTitle";
    public const string DataProtectionChooseManifestTitle =
        "DataProtectionChooseManifestTitle";
    public const string DataProtectionInspectHeading =
        "DataProtectionInspectHeading";
    public const string DataProtectionInspectDescription =
        "DataProtectionInspectDescription";
    public const string DataProtectionInspectBackup =
        "DataProtectionInspectBackup";
    public const string DataProtectionInspectCreatedBackup =
        "DataProtectionInspectCreatedBackup";
    public const string DataProtectionInspectCreatedBackupAccessibleNameFormat =
        "DataProtectionInspectCreatedBackupAccessibleNameFormat";
    public const string DataProtectionInspectCreatedBackupChanged =
        "DataProtectionInspectCreatedBackupChanged";
    public const string DataProtectionOpenCreatedBackupFolder =
        "DataProtectionOpenCreatedBackupFolder";
    public const string
        DataProtectionOpenCreatedBackupFolderAccessibleNameFormat =
            "DataProtectionOpenCreatedBackupFolderAccessibleNameFormat";
    public const string DataProtectionOpenCreatedBackupFolderInProgress =
        "DataProtectionOpenCreatedBackupFolderInProgress";
    public const string
        DataProtectionOpenCreatedBackupFolderRequestedFormat =
            "DataProtectionOpenCreatedBackupFolderRequestedFormat";
    public const string
        DataProtectionOpenCreatedBackupFolderUnavailableFormat =
            "DataProtectionOpenCreatedBackupFolderUnavailableFormat";
    public const string
        DataProtectionOpenCreatedBackupFolderRejectedFormat =
            "DataProtectionOpenCreatedBackupFolderRejectedFormat";
    public const string
        DataProtectionOpenCreatedBackupFolderFailedFormat =
            "DataProtectionOpenCreatedBackupFolderFailedFormat";
    public const string DataProtectionInspectInProgress =
        "DataProtectionInspectInProgress";
    public const string DataProtectionInspectInputChanged =
        "DataProtectionInspectInputChanged";
    public const string DataProtectionInspectCancelled =
        "DataProtectionInspectCancelled";
    public const string DataProtectionInspectUnavailable =
        "DataProtectionInspectUnavailable";
    public const string DataProtectionInspectFailedFormat =
        "DataProtectionInspectFailedFormat";
    public const string DataProtectionInspectIdentityFormat =
        "DataProtectionInspectIdentityFormat";
    public const string DataProtectionInspectSourceLegacy =
        "DataProtectionInspectSourceLegacy";
    public const string DataProtectionInspectSourceAssignedFormat =
        "DataProtectionInspectSourceAssignedFormat";
    public const string DataProtectionInspectSourceUnknown =
        "DataProtectionInspectSourceUnknown";
    public const string DataProtectionInspectCompletenessFormat =
        "DataProtectionInspectCompletenessFormat";
    public const string DataProtectionInspectCompletenessMetadataOnly =
        "DataProtectionInspectCompletenessMetadataOnly";
    public const string DataProtectionInspectCompletenessMetadataPartial =
        "DataProtectionInspectCompletenessMetadataPartial";
    public const string DataProtectionInspectCompletenessOriginalsPartial =
        "DataProtectionInspectCompletenessOriginalsPartial";
    public const string DataProtectionInspectCompletenessOriginalsComplete =
        "DataProtectionInspectCompletenessOriginalsComplete";
    public const string DataProtectionInspectCompletenessUnknown =
        "DataProtectionInspectCompletenessUnknown";
    public const string DataProtectionInspectOriginalsFormat =
        "DataProtectionInspectOriginalsFormat";
    public const string DataProtectionInspectOriginalsHeading =
        "DataProtectionInspectOriginalsHeading";
    public const string DataProtectionInspectOriginalsScopeLabel =
        "DataProtectionInspectOriginalsScopeLabel";
    public const string DataProtectionInspectOriginalsScopeAll =
        "DataProtectionInspectOriginalsScopeAll";
    public const string DataProtectionInspectOriginalsScopeOmitted =
        "DataProtectionInspectOriginalsScopeOmitted";
    public const string DataProtectionInspectOriginalsScopeAllFormat =
        "DataProtectionInspectOriginalsScopeAllFormat";
    public const string DataProtectionInspectOriginalsScopeOmittedFormat =
        "DataProtectionInspectOriginalsScopeOmittedFormat";
    public const string DataProtectionInspectOriginalsEmpty =
        "DataProtectionInspectOriginalsEmpty";
    public const string DataProtectionInspectOriginalsOmittedEmpty =
        "DataProtectionInspectOriginalsOmittedEmpty";
    public const string DataProtectionInspectOriginalsPageFormat =
        "DataProtectionInspectOriginalsPageFormat";
    public const string DataProtectionInspectOriginalsOmittedPageFormat =
        "DataProtectionInspectOriginalsOmittedPageFormat";
    public const string DataProtectionInspectOriginalsPrevious =
        "DataProtectionInspectOriginalsPrevious";
    public const string DataProtectionInspectOriginalsNext =
        "DataProtectionInspectOriginalsNext";
    public const string DataProtectionInspectOriginalIncluded =
        "DataProtectionInspectOriginalIncluded";
    public const string DataProtectionInspectOriginalOmitted =
        "DataProtectionInspectOriginalOmitted";
    public const string DataProtectionInspectOriginalRootFormat =
        "DataProtectionInspectOriginalRootFormat";
    public const string DataProtectionInspectOriginalPathFormat =
        "DataProtectionInspectOriginalPathFormat";
    public const string DataProtectionInspectOriginalIncludedDetailsFormat =
        "DataProtectionInspectOriginalIncludedDetailsFormat";
    public const string DataProtectionInspectOriginalOmittedDetailsFormat =
        "DataProtectionInspectOriginalOmittedDetailsFormat";
    public const string DataProtectionInspectOriginalVersionUnknown =
        "DataProtectionInspectOriginalVersionUnknown";
    public const string DataProtectionInspectOriginalAccessibleNameFormat =
        "DataProtectionInspectOriginalAccessibleNameFormat";
    public const string DataProtectionInspectChecksHeading =
        "DataProtectionInspectChecksHeading";
    public const string DataProtectionInspectChecksSummaryFormat =
        "DataProtectionInspectChecksSummaryFormat";
    public const string DataProtectionInspectCheckFormat =
        "DataProtectionInspectCheckFormat";
    public const string DataProtectionInspectCheckPassed =
        "DataProtectionInspectCheckPassed";
    public const string DataProtectionInspectCheckFailed =
        "DataProtectionInspectCheckFailed";
    public const string DataProtectionInspectCheckUnavailable =
        "DataProtectionInspectCheckUnavailable";
    public const string DataProtectionInspectCheckNoOriginals =
        "DataProtectionInspectCheckNoOriginals";
    public const string DataProtectionInspectNotFullRecoverability =
        "DataProtectionInspectNotFullRecoverability";
    public const string DataProtectionInspectCheckManifestSha256 =
        "DataProtectionInspectCheckManifestSha256";
    public const string DataProtectionInspectCheckDatabaseSha256 =
        "DataProtectionInspectCheckDatabaseSha256";
    public const string DataProtectionInspectCheckDatabaseCatalog =
        "DataProtectionInspectCheckDatabaseCatalog";
    public const string DataProtectionInspectCheckIntegrity =
        "DataProtectionInspectCheckIntegrity";
    public const string DataProtectionInspectCheckForeignKey =
        "DataProtectionInspectCheckForeignKey";
    public const string DataProtectionInspectCheckUiPreferences =
        "DataProtectionInspectCheckUiPreferences";
    public const string DataProtectionInspectCheckDurableMembers =
        "DataProtectionInspectCheckDurableMembers";
    public const string DataProtectionInspectCheckOriginals =
        "DataProtectionInspectCheckOriginals";
    public const string DataProtectionInspectCheckOther =
        "DataProtectionInspectCheckOther";
    public const string DataProtectionInspectResultAccessibleNameFormat =
        "DataProtectionInspectResultAccessibleNameFormat";
    public const string LanguageSystem = "UiPreferencesLanguageSystem";
    public const string LanguageChinese = "UiPreferencesLanguageChinese";
    public const string LanguageEnglish = "UiPreferencesLanguageEnglish";
    public const string AppearanceSystem = "UiPreferencesAppearanceSystem";
    public const string AppearanceLight = "UiPreferencesAppearanceLight";
    public const string AppearanceDark = "UiPreferencesAppearanceDark";
    public const string Saved = "UiPreferencesSaved";
    public const string SessionOnly = "UiPreferencesSessionOnly";
    public const string MissingFallback = "UiPreferencesMissingFallback";
    public const string InvalidFallback = "UiPreferencesInvalidFallback";
    public const string UnreadableFallback = "UiPreferencesUnreadableFallback";
    public const string BatchIngestReviewRangeFormat = "BatchIngestReviewRangeFormat";
    public const string BatchIngestReviewEmpty = "BatchIngestReviewEmpty";
    public const string BatchIngestReviewNoneReady = "BatchIngestReviewNoneReady";
    public const string BatchIngestReviewRowFormat = "BatchIngestReviewRowFormat";
    public const string BatchIngestReviewNoName = "BatchIngestReviewNoName";
    public const string BatchIngestReviewReady = "BatchIngestReviewReady";
    public const string BatchIngestReviewProcessing = "BatchIngestReviewProcessing";
    public const string BatchIngestReviewConflict = "BatchIngestReviewConflict";
    public const string BatchIngestReviewRecovery = "BatchIngestReviewRecovery";
    public const string BatchIngestReviewChanged = "BatchIngestReviewChanged";
    public const string BatchIngestReadyCount = "BatchIngestReadyCount";
    public const string BatchIngestRequiresProcessingCount =
        "BatchIngestRequiresProcessingCount";
    public const string BatchIngestConflictCount = "BatchIngestConflictCount";
    public const string BatchIngestRecoveryBlockedCount =
        "BatchIngestRecoveryBlockedCount";
    public const string BatchIngestChangedCount = "BatchIngestChangedCount";
    public const string BatchIngestTargetSpaceHeading =
        "BatchIngestTargetSpaceHeading";
    public const string BatchIngestTargetSpaceNameLabel =
        "BatchIngestTargetSpaceNameLabel";
    public const string BatchIngestTargetSpaceIdLabel =
        "BatchIngestTargetSpaceIdLabel";
    public const string BatchIngestTargetSpaceHelp =
        "BatchIngestTargetSpaceHelp";
    public const string BatchIngestConfirmAvailableHelp =
        "BatchIngestConfirmAvailableHelp";
    public const string BatchIngestConfirmUnavailableHelp =
        "BatchIngestConfirmUnavailableHelp";
    public const string WindowTitle = "WindowTitle";
    public const string ShellSpaceIdentityShortIdFormat =
        "ShellSpaceIdentityShortIdFormat";
    public const string ShellSpaceIdentityAccessibleNameFormat =
        "ShellSpaceIdentityAccessibleNameFormat";
    public const string ShellSpaceIdentityIdAccessibleNameFormat =
        "ShellSpaceIdentityIdAccessibleNameFormat";
    public const string ShellSpaceIdentityWindowTitleFormat =
        "ShellSpaceIdentityWindowTitleFormat";
    public const string LibraryMissingRecordsCount =
        "LibraryMissingRecordsCount";
    public const string LibraryMissingRecordAccessibleName =
        "LibraryMissingRecordAccessibleName";
    public const string LibraryMissingRecordChooseCandidateTitle =
        "LibraryMissingRecordChooseCandidateTitle";
    public const string LibraryMissingRecordCandidateChecking =
        "LibraryMissingRecordCandidateChecking";
    public const string LibraryMissingRecordCandidateCancelled =
        "LibraryMissingRecordCandidateCancelled";
    public const string LibraryMissingRecordCandidateMatch =
        "LibraryMissingRecordCandidateMatch";
    public const string LibraryMissingRecordCandidateMismatch =
        "LibraryMissingRecordCandidateMismatch";
    public const string LibraryMissingRecordCandidateUnverifiable =
        "LibraryMissingRecordCandidateUnverifiable";
    public const string LibraryMissingRecordCandidateExpectedFormat =
        "LibraryMissingRecordCandidateExpectedFormat";
    public const string LibraryMissingRecordCandidateActualFormat =
        "LibraryMissingRecordCandidateActualFormat";
    public const string LibraryMissingRecordCandidatePathFormat =
        "LibraryMissingRecordCandidatePathFormat";
    public const string LibraryMissingRecordCandidateReasonFormat =
        "LibraryMissingRecordCandidateReasonFormat";
    public const string LibraryMissingReassociateProposalFormat =
        "LibraryMissingReassociateProposalFormat";
    public const string LibraryMissingReassociateOutsideRoot =
        "LibraryMissingReassociateOutsideRoot";
    public const string LibraryMissingReassociateNestedPath =
        "LibraryMissingReassociateNestedPath";
    public const string LibraryMissingReassociateExtensionMismatch =
        "LibraryMissingReassociateExtensionMismatch";
    public const string LibraryMissingReassociateUnsupported =
        "LibraryMissingReassociateUnsupported";
    public const string LibraryMissingReassociateWarning =
        "LibraryMissingReassociateWarning";
    public const string LibraryMissingReassociateTitle =
        "LibraryMissingReassociateTitle";
    public const string LibraryMissingReassociatePrimary =
        "LibraryMissingReassociatePrimary";
    public const string LibraryMissingReassociateDialogName =
        "LibraryMissingReassociateDialogName";
    public const string LibraryMissingReassociated =
        "LibraryMissingReassociated";
    public const string LibraryMissingReassociatedCleanupUnconfirmed =
        "LibraryMissingReassociatedCleanupUnconfirmed";
    public const string LibraryMissingReassociatedRefreshCancelled =
        "LibraryMissingReassociatedRefreshCancelled";
    public const string LibraryMissingReassociatedRefreshFailed =
        "LibraryMissingReassociatedRefreshFailed";
    public const string LibraryMissingReassociationCancelled =
        "LibraryMissingReassociationCancelled";
    public const string LibraryMissingReassociationFailed =
        "LibraryMissingReassociationFailed";
    public const string LibraryMissingReassociateRecordMissing =
        "LibraryMissingReassociateRecordMissing";
    public const string LibraryMissingReassociateReappeared =
        "LibraryMissingReassociateReappeared";
    public const string LibraryMissingReassociateChanged =
        "LibraryMissingReassociateChanged";
    public const string LibraryMissingReassociateRootChanged =
        "LibraryMissingReassociateRootChanged";
    public const string LibraryMissingReassociateTargetOccupied =
        "LibraryMissingReassociateTargetOccupied";
    public const string LibraryMissingReassociateContentChanged =
        "LibraryMissingReassociateContentChanged";
    public const string LibraryMissingReassociateActiveOperation =
        "LibraryMissingReassociateActiveOperation";
    public const string LibraryMissingReassociateOperationConflict =
        "LibraryMissingReassociateOperationConflict";
    public const string LibraryMissingReassociateCommitUnknown =
        "LibraryMissingReassociateCommitUnknown";
    public const string SettingsLoadFailed = "SettingsLoadFailed";
    public const string AutoScanSettingsSaveFailed =
        "AutoScanSettingsSaveFailed";
    public const string PageRefreshSettingsSaveFailed =
        "PageRefreshSettingsSaveFailed";
    public const string RefreshIntervalSaveFailed =
        "RefreshIntervalSaveFailed";
    public const string SettingsNotScanned = "SettingsNotScanned";
    public const string SettingsNoScanResult = "SettingsNoScanResult";
    public const string SettingsChecking = "SettingsChecking";
    public const string SettingsToolAvailableFormat =
        "SettingsToolAvailableFormat";
    public const string SettingsUnknownVersion = "SettingsUnknownVersion";
    public const string SettingsToolUnavailableFormat =
        "SettingsToolUnavailableFormat";
    public const string SettingsChooseInboxDirectoryTitle =
        "SettingsChooseInboxDirectoryTitle";
    public const string SettingsChooseLibraryDirectoryTitle =
        "SettingsChooseLibraryDirectoryTitle";
    public const string SettingsChooseWorkDirectoryTitle =
        "SettingsChooseWorkDirectoryTitle";
    public const string SettingsFixDirectories = "SettingsFixDirectories";
    public const string SettingsSaved = "SettingsSaved";
    public const string SettingsDirectoriesSavedStartupPending =
        "SettingsDirectoriesSavedStartupPending";
    public const string SettingsAutoScanName = "SettingsAutoScanName";
    public const string SettingsPageRefreshName = "SettingsPageRefreshName";
    public const string SettingsRefreshIntervalRange =
        "SettingsRefreshIntervalRange";
    public const string SettingsSaveDirectoriesFirst =
        "SettingsSaveDirectoriesFirst";
    public const string SettingsRefreshSaved = "SettingsRefreshSaved";
    public const string SettingsRefreshSaveFailed =
        "SettingsRefreshSaveFailed";
    public const string SettingsLastScanFormat = "SettingsLastScanFormat";
    public const string SettingsNamedIntervalRangeFormat =
        "SettingsNamedIntervalRangeFormat";
    public const string SettingsIntervalFiveSeconds =
        "SettingsIntervalFiveSeconds";
    public const string SettingsIntervalTenSeconds =
        "SettingsIntervalTenSeconds";
    public const string SettingsIntervalThirtySeconds =
        "SettingsIntervalThirtySeconds";
    public const string SettingsIntervalSixtySeconds =
        "SettingsIntervalSixtySeconds";
    public const string SettingsIntervalCustom = "SettingsIntervalCustom";
    public const string DiagnosticsNotChecked = "DiagnosticsNotChecked";
    public const string DiagnosticsChecking = "DiagnosticsChecking";
    public const string DiagnosticsRechecking = "DiagnosticsRechecking";
    public const string DiagnosticsLastCheckedFormat =
        "DiagnosticsLastCheckedFormat";
    public const string DiagnosticsRunFailedFormat =
        "DiagnosticsRunFailedFormat";
    public const string DiagnosticsCopySucceeded = "DiagnosticsCopySucceeded";
    public const string DiagnosticsStatusHealthy = "DiagnosticsStatusHealthy";
    public const string DiagnosticsStatusAttention =
        "DiagnosticsStatusAttention";
    public const string DiagnosticsStatusUnavailable =
        "DiagnosticsStatusUnavailable";
    public const string DiagnosticsCategoryFolders =
        "DiagnosticsCategoryFolders";
    public const string DiagnosticsCategoryDatabase =
        "DiagnosticsCategoryDatabase";
    public const string DiagnosticsCategoryTools = "DiagnosticsCategoryTools";
    public const string DiagnosticsCategoryBackground =
        "DiagnosticsCategoryBackground";
    public const string DiagnosticsCategoryRuntime =
        "DiagnosticsCategoryRuntime";
    public const string DiagnosticsAccessibleNameFormat =
        "DiagnosticsAccessibleNameFormat";
    public const string SettingsFieldInbox = "SettingsFieldInbox";
    public const string SettingsFieldLibrary = "SettingsFieldLibrary";
    public const string SettingsFieldWork = "SettingsFieldWork";
    public const string SettingsDirectoryRequiredFormat =
        "SettingsDirectoryRequiredFormat";
    public const string SettingsDirectoryNotAbsoluteFormat =
        "SettingsDirectoryNotAbsoluteFormat";
    public const string SettingsDirectoryNotFoundFormat =
        "SettingsDirectoryNotFoundFormat";
    public const string SettingsDirectoryNotWritableFormat =
        "SettingsDirectoryNotWritableFormat";
    public const string SettingsDirectoriesOverlap =
        "SettingsDirectoriesOverlap";
    public const string SettingsValidationFailed =
        "SettingsValidationFailed";
    public const string SettingsManagedScope = "SettingsManagedScope";
    public const string SettingsManagedIdentityUnknown =
        "SettingsManagedIdentityUnknown";
    public const string SettingsManagedPathsMismatch =
        "SettingsManagedPathsMismatch";
    public const string SettingsManagedLeaseMismatch =
        "SettingsManagedLeaseMismatch";
    public const string ReadOnlyIpcDisabled = "ReadOnlyIpcDisabled";
    public const string ReadOnlyIpcEnabledFormat =
        "ReadOnlyIpcEnabledFormat";
    public const string ReadOnlyIpcUnavailable = "ReadOnlyIpcUnavailable";
    public const string ReadOnlyIpcClosed = "ReadOnlyIpcClosed";
    public const string ReadOnlyIpcBusy = "ReadOnlyIpcBusy";
    public const string ReadOnlyIpcEnabled = "ReadOnlyIpcEnabled";
    public const string ReadOnlyIpcAlreadyEnabled =
        "ReadOnlyIpcAlreadyEnabled";
    public const string ReadOnlyIpcRevoked = "ReadOnlyIpcRevoked";
    public const string ReadOnlyIpcCopySucceeded =
        "ReadOnlyIpcCopySucceeded";
    public const string ReadOnlyIpcCopyFailed = "ReadOnlyIpcCopyFailed";
    public const string ReadOnlyIpcCancelled = "ReadOnlyIpcCancelled";
    public const string ReadOnlyIpcUnknownError =
        "ReadOnlyIpcUnknownError";
    public const string ReadOnlyIpcEnableFailedFormat =
        "ReadOnlyIpcEnableFailedFormat";
    public const string ReadOnlyIpcRevokeFailedFormat =
        "ReadOnlyIpcRevokeFailedFormat";
    public const string ReadOnlyIpcEndpointFormat =
        "ReadOnlyIpcEndpointFormat";
    public const string ReadOnlyIpcExpiresFormat =
        "ReadOnlyIpcExpiresFormat";
    public const string InboxCardAccessibleNameFormat =
        "InboxCardAccessibleNameFormat";
    public const string InboxStatusQueued = "InboxStatusQueued";
    public const string InboxStatusWaitingForStability =
        "InboxStatusWaitingForStability";
    public const string InboxStatusAnalyzing = "InboxStatusAnalyzing";
    public const string InboxStatusReadyToIngest =
        "InboxStatusReadyToIngest";
    public const string InboxStatusRequiresProcessing =
        "InboxStatusRequiresProcessing";
    public const string InboxStatusIngesting = "InboxStatusIngesting";
    public const string InboxStatusConflictBlocked =
        "InboxStatusConflictBlocked";
    public const string InboxStatusCleanupPending =
        "InboxStatusCleanupPending";
    public const string InboxStatusCompleted = "InboxStatusCompleted";
    public const string InboxStatusRecoveryBlocked =
        "InboxStatusRecoveryBlocked";
    public const string InboxStatusUnknown = "InboxStatusUnknown";
    public const string InboxProcessingStepCheckSources =
        "InboxProcessingStepCheckSources";
    public const string InboxProcessingStepMerge =
        "InboxProcessingStepMerge";
    public const string InboxProcessingStepVerifyOutput =
        "InboxProcessingStepVerifyOutput";
    public const string InboxProcessingStepWaitingToStart =
        "InboxProcessingStepWaitingToStart";
    public const string InboxProcessingStepProcessing =
        "InboxProcessingStepProcessing";
    public const string InboxProcessingStepUnavailable =
        "InboxProcessingStepUnavailable";
    public const string InboxProcessingProgressFormat =
        "InboxProcessingProgressFormat";
    public const string InboxBatchMediaCountFormat =
        "InboxBatchMediaCountFormat";
    public const string InboxBatchStateSummaryFormat =
        "InboxBatchStateSummaryFormat";
    public const string InboxBatchFilterAvailableFormat = "InboxBatchFilterAvailableFormat";
    public const string InboxBatchFilterAppliedFormat = "InboxBatchFilterAppliedFormat";
    public const string InboxBatchFilterEmpty = "InboxBatchFilterEmpty";
    public const string InboxBatchFilterLoading = "InboxBatchFilterLoading";
    public const string InboxBatchFilterSavePending = "InboxBatchFilterSavePending";
    public const string InboxBatchFilterFailed = "InboxBatchFilterFailed";
    public const string InboxBatchReviewBusy = "InboxBatchReviewBusy";
    public const string InboxBatchReviewChanged = "InboxBatchReviewChanged";
    public const string InboxBatchReviewFailed = "InboxBatchReviewFailed";
    public const string InboxBatchNoReady = "InboxBatchNoReady";
    public const string InboxBatchResultUnknown = "InboxBatchResultUnknown";
    public const string InboxBatchRefreshFailed = "InboxBatchRefreshFailed";
    public const string InboxBatchStopRequested = "InboxBatchStopRequested";
    public const string InboxBatchStopped = "InboxBatchStopped";
    public const string InboxScanRunning = "InboxScanRunning";
    public const string InboxListReading = "InboxListReading";
    public const string InboxListReadFailed = "InboxListReadFailed";
    public const string InboxFilterReading = "InboxFilterReading";
    public const string InboxFilterSaveFailed = "InboxFilterSaveFailed";
    public const string InboxFilterReadFailed = "InboxFilterReadFailed";
    public const string InboxFilterNoMatches = "InboxFilterNoMatches";
    public const string InboxFilterMatchesFormat = "InboxFilterMatchesFormat";
    public const string InboxNoFiles = "InboxNoFiles";
    public const string InboxReadingSelection = "InboxReadingSelection";
    public const string InboxDetailsReadFailed = "InboxDetailsReadFailed";
    public const string InboxMissingReviewFormat = "InboxMissingReviewFormat";
    public const string InboxMissingReviewSpaceHeading =
        "InboxMissingReviewSpaceHeading";
    public const string InboxMissingReviewSpaceNameLabel =
        "InboxMissingReviewSpaceNameLabel";
    public const string InboxMissingReviewSpaceIdLabel =
        "InboxMissingReviewSpaceIdLabel";
    public const string InboxMissingReviewSpaceHelp =
        "InboxMissingReviewSpaceHelp";
    public const string InboxMissingSaving = "InboxMissingSaving";
    public const string InboxMissingChanged = "InboxMissingChanged";
    public const string InboxMissingAlreadyAbsent = "InboxMissingAlreadyAbsent";
    public const string InboxMissingHistory = "InboxMissingHistory";
    public const string InboxMissingUnavailable = "InboxMissingUnavailable";
    public const string InboxMissingClearing = "InboxMissingClearing";
    public const string InboxMissingUnknown = "InboxMissingUnknown";
    public const string InboxMissingCancelled = "InboxMissingCancelled";
    public const string InboxBatchPreparing = "InboxBatchPreparing";
    public const string InboxBatchProcessingItemFormat =
        "InboxBatchProcessingItemFormat";
    public const string InboxFilterAll = "InboxFilterAll";
    public const string InboxFilterReady = "InboxFilterReady";
    public const string InboxFilterRequiresProcessing =
        "InboxFilterRequiresProcessing";
    public const string InboxFilterConflict = "InboxFilterConflict";
    public const string InboxStatusProcessing = "InboxStatusProcessing";
    public const string InboxStatusInterrupted = "InboxStatusInterrupted";
    public const string InboxStatusSourceMissing = "InboxStatusSourceMissing";
    public const string InboxStatusFailed = "InboxStatusFailed";
    public const string InboxLoadDetailsFailedFormat =
        "InboxLoadDetailsFailedFormat";
    public const string InboxSelectionChanged = "InboxSelectionChanged";
    public const string InboxBatchMetadataUpdatedFormat =
        "InboxBatchMetadataUpdatedFormat";
    public const string InboxBatchProcessingSummaryFormat =
        "InboxBatchProcessingSummaryFormat";
    public const string InboxBatchIngestSummaryFormat =
        "InboxBatchIngestSummaryFormat";
    public const string InboxListRefreshFailedFormat =
        "InboxListRefreshFailedFormat";
    public const string InboxPageNoChangeFormat =
        "InboxPageNoChangeFormat";
    public const string InboxScanCompletedFormat =
        "InboxScanCompletedFormat";
    public const string InboxScanNoChangeFormat =
        "InboxScanNoChangeFormat";
    public const string InboxScanNotConfigured =
        "InboxScanNotConfigured";
    public const string InboxScanInvalidConfiguration =
        "InboxScanInvalidConfiguration";
    public const string InboxScanFailed = "InboxScanFailed";
    public const string InboxMissingCleared = "InboxMissingCleared";
    public const string InboxRecoveryCheckCompleted =
        "InboxRecoveryCheckCompleted";
    public const string InboxRecoveryRetryUnsafe = "InboxRecoveryRetryUnsafe";
    public const string InboxCleanupRetryCompleted =
        "InboxCleanupRetryCompleted";
    public const string InboxCleanupRetryStillPending =
        "InboxCleanupRetryStillPending";
    public const string InboxCleanupRetrySourceChanged =
        "InboxCleanupRetrySourceChanged";
    public const string InboxCleanupRetryUnknown =
        "InboxCleanupRetryUnknown";
    public const string InboxCleanupRetryRefreshFailedFormat =
        "InboxCleanupRetryRefreshFailedFormat";
    public const string InboxRecoveryLocationOpened =
        "InboxRecoveryLocationOpened";
    public const string InboxRecoveryLocationUnavailable =
        "InboxRecoveryLocationUnavailable";
    public const string InboxAutomaticRefreshFailedFormat =
        "InboxAutomaticRefreshFailedFormat";
    public const string InboxItemMissing = "InboxItemMissing";
    public const string InboxAutomaticScanFailed =
        "InboxAutomaticScanFailed";
    public const string InboxConflictChanged = "InboxConflictChanged";
    public const string InboxProcessingQueued = "InboxProcessingQueued";
    public const string InboxProcessingAlreadyActive =
        "InboxProcessingAlreadyActive";
    public const string InboxProcessingCancelled = "InboxProcessingCancelled";
    public const string InboxProcessingStopping = "InboxProcessingStopping";
    public const string InboxProcessingNotEligible =
        "InboxProcessingNotEligible";
    public const string InboxProcessingToolUnavailable =
        "InboxProcessingToolUnavailable";
    public const string InboxProcessingSourceMissing =
        "InboxProcessingSourceMissing";
    public const string InboxProcessingSourceChanged =
        "InboxProcessingSourceChanged";
    public const string InboxProcessingShuttingDown =
        "InboxProcessingShuttingDown";
    public const string InboxProcessingFailed = "InboxProcessingFailed";
    public const string InboxProcessingIncomplete =
        "InboxProcessingIncomplete";
    public const string InboxProcessingRestoreReconfirmationRequired =
        "InboxProcessingRestoreReconfirmationRequired";
    public const string InboxIngestCompleted = "InboxIngestCompleted";
    public const string InboxIngestConflictBlocked =
        "InboxIngestConflictBlocked";
    public const string InboxIngestSkipped = "InboxIngestSkipped";
    public const string InboxIngestConflictChanged =
        "InboxIngestConflictChanged";
    public const string InboxIngestRequiresProcessing =
        "InboxIngestRequiresProcessing";
    public const string InboxIngestSourceMissing =
        "InboxIngestSourceMissing";
    public const string InboxIngestSourceChanged =
        "InboxIngestSourceChanged";
    public const string InboxIngestCleanupPending =
        "InboxIngestCleanupPending";
    public const string InboxIngestShuttingDown = "InboxIngestShuttingDown";
    public const string InboxIngestIncomplete = "InboxIngestIncomplete";
    public const string InboxInspectorWaitingToStart =
        "InboxInspectorWaitingToStart";
    public const string InboxInspectorRecoveryBlocked =
        "InboxInspectorRecoveryBlocked";
    public const string InboxInspectorCleanupScheduled =
        "InboxInspectorCleanupScheduled";
    public const string InboxInspectorCleanupManual =
        "InboxInspectorCleanupManual";
    public const string InboxInspectorStateRequiresProcessing =
        "InboxInspectorStateRequiresProcessing";
    public const string InboxInspectorStateQueued =
        "InboxInspectorStateQueued";
    public const string InboxInspectorStateProcessing =
        "InboxInspectorStateProcessing";
    public const string InboxInspectorStateInterrupted =
        "InboxInspectorStateInterrupted";
    public const string InboxInspectorStateConflict =
        "InboxInspectorStateConflict";
    public const string InboxInspectorStateSourceMissing =
        "InboxInspectorStateSourceMissing";
    public const string InboxInspectorStateFailed =
        "InboxInspectorStateFailed";
    public const string InboxInspectorStateCleanupPending =
        "InboxInspectorStateCleanupPending";
    public const string InboxInspectorStateRecoveryBlocked =
        "InboxInspectorStateRecoveryBlocked";
    public const string MetadataEditorMissingDocument =
        "MetadataEditorMissingDocument";
    public const string MetadataEditorVersionConflict =
        "MetadataEditorVersionConflict";
    public const string MetadataEditorSaveFailed = "MetadataEditorSaveFailed";
    public const string LibraryMediaKindImage = "LibraryMediaKindImage";
    public const string LibraryMediaKindVideo = "LibraryMediaKindVideo";
    public const string LibraryMediaKindComic = "LibraryMediaKindComic";
    public const string LibraryMediaKindEBook = "LibraryMediaKindEBook";
    public const string LibraryMediaKindUnknown = "LibraryMediaKindUnknown";
    public const string LibraryAvailabilityAvailable =
        "LibraryAvailabilityAvailable";
    public const string LibraryAvailabilityConfirmedMissing =
        "LibraryAvailabilityConfirmedMissing";
    public const string LibraryAvailabilityRootMissing =
        "LibraryAvailabilityRootMissing";
    public const string LibraryAvailabilityVolumeNotReady =
        "LibraryAvailabilityVolumeNotReady";
    public const string LibraryAvailabilityAccessDenied =
        "LibraryAvailabilityAccessDenied";
    public const string LibraryAvailabilityIoUnavailable =
        "LibraryAvailabilityIoUnavailable";
    public const string LibraryAvailabilityInvalidPath =
        "LibraryAvailabilityInvalidPath";
    public const string LibraryAvailabilityUnknown =
        "LibraryAvailabilityUnknown";
    public const string LibraryLifecycleActive =
        "LibraryLifecycleActive";
    public const string LibraryLifecycleArchived =
        "LibraryLifecycleArchived";
    public const string LibraryLifecycleRemoved =
        "LibraryLifecycleRemoved";
    public const string LibraryLifecycleUnknown =
        "LibraryLifecycleUnknown";
    public const string LibraryLifecycleHistoryShow =
        "LibraryLifecycleHistoryShow";
    public const string LibraryLifecycleHistoryHide =
        "LibraryLifecycleHistoryHide";
    public const string LibraryLifecycleHistoryHeading =
        "LibraryLifecycleHistoryHeading";
    public const string LibraryLifecycleHistoryHelp =
        "LibraryLifecycleHistoryHelp";
    public const string LibraryLifecycleHistoryEmpty =
        "LibraryLifecycleHistoryEmpty";
    public const string LibraryLifecycleHistoryLoading =
        "LibraryLifecycleHistoryLoading";
    public const string LibraryLifecycleHistoryUnavailable =
        "LibraryLifecycleHistoryUnavailable";
    public const string LibraryLifecycleHistoryFailed =
        "LibraryLifecycleHistoryFailed";
    public const string LibraryLifecycleHistoryHasMore =
        "LibraryLifecycleHistoryHasMore";
    public const string LibraryLifecycleHistoryLoadMore =
        "LibraryLifecycleHistoryLoadMore";
    public const string LibraryLifecycleHistoryLoadMoreFailed =
        "LibraryLifecycleHistoryLoadMoreFailed";
    public const string LibraryLifecycleHistoryInvalidFormat =
        "LibraryLifecycleHistoryInvalidFormat";
    public const string LibraryLifecycleHistoryTransitionFormat =
        "LibraryLifecycleHistoryTransitionFormat";
    public const string LibraryLifecycleHistoryOperationIdFormat =
        "LibraryLifecycleHistoryOperationIdFormat";
    public const string LibraryLifecycleHistoryAccessibleFormat =
        "LibraryLifecycleHistoryAccessibleFormat";
    public const string LibraryCardAccessibleNameFormat =
        "LibraryCardAccessibleNameFormat";
    public const string LibraryCardAccessibleWarningFormat =
        "LibraryCardAccessibleWarningFormat";
    public const string LibraryFilterMediaFormat =
        "LibraryFilterMediaFormat";
    public const string LibraryFilterAuthorFormat =
        "LibraryFilterAuthorFormat";
    public const string LibraryFilterSeriesFormat =
        "LibraryFilterSeriesFormat";
    public const string LibraryFilterTagFormat = "LibraryFilterTagFormat";
    public const string LibraryFilterLifecycleFormat =
        "LibraryFilterLifecycleFormat";
    public const string LibraryFilterMissingAuthors =
        "LibraryFilterMissingAuthors";
    public const string LibraryFilterMissingSeries =
        "LibraryFilterMissingSeries";
    public const string LibraryFilterMissingTags =
        "LibraryFilterMissingTags";
    public const string LibraryFilterDisplayNameCustomized =
        "LibraryFilterDisplayNameCustomized";
    public const string LibraryFilterDisplayNameActual =
        "LibraryFilterDisplayNameActual";
    public const string LibraryFilterReadingProgressInProgress =
        "LibraryFilterReadingProgressInProgress";
    public const string LibraryFilterReadingProgressHasSavedPosition =
        "LibraryFilterReadingProgressHasSavedPosition";
    public const string LibraryFilterFavoritesOnly =
        "LibraryFilterFavoritesOnly";
    public const string LibraryFilterSearchScopeMusicTags =
        "LibraryFilterSearchScopeMusicTags";
    public const string LibraryFavoriteAdd = "LibraryFavoriteAdd";
    public const string LibraryFavoriteRemove = "LibraryFavoriteRemove";
    public const string LibraryFavoriteUnavailable =
        "LibraryFavoriteUnavailable";
    public const string LibraryFavoriteUnavailableAction =
        "LibraryFavoriteUnavailableAction";
    public const string LibraryFavoriteAdded = "LibraryFavoriteAdded";
    public const string LibraryFavoriteRemoved = "LibraryFavoriteRemoved";
    public const string LibraryFavoriteUnchanged =
        "LibraryFavoriteUnchanged";
    public const string LibraryFavoriteVersionConflict =
        "LibraryFavoriteVersionConflict";
    public const string LibraryFavoriteLifecycleConflict =
        "LibraryFavoriteLifecycleConflict";
    public const string LibraryFavoriteNotFound =
        "LibraryFavoriteNotFound";
    public const string LibraryFavoriteRefreshIncomplete =
        "LibraryFavoriteRefreshIncomplete";
    public const string LibraryFavoriteCommitOutcomeUnknown =
        "LibraryFavoriteCommitOutcomeUnknown";
    public const string LibraryFavoriteFailed =
        "LibraryFavoriteFailed";
    public const string LibraryRefreshCompleted = "LibraryRefreshCompleted";
    public const string LibraryPageNoChange = "LibraryPageNoChange";
    public const string LibraryRefreshFailedFormat =
        "LibraryRefreshFailedFormat";
    public const string LibrarySortSaveFailedFormat =
        "LibrarySortSaveFailedFormat";
    public const string LibraryAssetMissing = "LibraryAssetMissing";
    public const string LibraryAssetRevealUnavailable =
        "LibraryAssetRevealUnavailable";
    public const string LibraryLifecycleBindingUnknown =
        "LibraryLifecycleBindingUnknown";
    public const string LibraryLifecycleBindingChanged =
        "LibraryLifecycleBindingChanged";
    public const string LibraryMetadataOnlyReadOnly =
        "LibraryMetadataOnlyReadOnly";
    public const string LibraryStoredSha256Heading =
        "LibraryStoredSha256Heading";
    public const string LibraryStoredSha256Description =
        "LibraryStoredSha256Description";
    public const string LibraryStoredSha256ValueAutomationName =
        "LibraryStoredSha256ValueAutomationName";
    public const string LibraryLifecycleAssetIdentityFormat = "LibraryLifecycleAssetIdentityFormat";
    public const string LibraryArchiveDialogTitle =
        "LibraryArchiveDialogTitle";
    public const string LibraryArchiveDialogWarning =
        "LibraryArchiveDialogWarning";
    public const string LibraryArchiveDialogPrimary =
        "LibraryArchiveDialogPrimary";
    public const string LibraryRemoveDialogTitle =
        "LibraryRemoveDialogTitle";
    public const string LibraryRemoveDialogWarning =
        "LibraryRemoveDialogWarning";
    public const string LibraryRemoveDialogPrimary =
        "LibraryRemoveDialogPrimary";
    public const string LibraryRestoreDialogTitle =
        "LibraryRestoreDialogTitle";
    public const string LibraryRestoreDialogWarning =
        "LibraryRestoreDialogWarning";
    public const string LibraryRestoreDialogPrimary =
        "LibraryRestoreDialogPrimary";
    public const string LibraryLifecycleActionCancelledFormat =
        "LibraryLifecycleActionCancelledFormat";
    public const string LibraryLifecycleActionBlockedFormat =
        "LibraryLifecycleActionBlockedFormat";
    public const string LibraryLifecycleActionFailedFormat =
        "LibraryLifecycleActionFailedFormat";
    public const string LibraryLifecycleActionFailed =
        "LibraryLifecycleActionFailed";
    public const string LibraryLifecycleActionCommittedFormat =
        "LibraryLifecycleActionCommittedFormat";
    public const string LibraryLifecycleActionCommittedWithWarningFormat =
        "LibraryLifecycleActionCommittedWithWarningFormat";
    public const string LibraryLifecycleActionCommittedRefreshCancelledFormat =
        "LibraryLifecycleActionCommittedRefreshCancelledFormat";
    public const string LibraryLifecycleActionCommittedRefreshFailedFormat =
        "LibraryLifecycleActionCommittedRefreshFailedFormat";
    public const string
        LibraryLifecycleActionCommittedRefreshCancelledWithWarningsFormat =
        "LibraryLifecycleActionCommittedRefreshCancelledWithWarningsFormat";
    public const string
        LibraryLifecycleActionCommittedRefreshFailedWithWarningsFormat =
        "LibraryLifecycleActionCommittedRefreshFailedWithWarningsFormat";
    public const string LibraryRestoreSelected = "LibraryRestoreSelected";
    public const string LibraryRestoreCancelled =
        "LibraryRestoreCancelled";
    public const string LibraryRestoreCommitted =
        "LibraryRestoreCommitted";
    public const string LibraryRestoreCommittedWithWarningFormat =
        "LibraryRestoreCommittedWithWarningFormat";
    public const string LibraryRestoreCommittedRefreshCancelled =
        "LibraryRestoreCommittedRefreshCancelled";
    public const string LibraryRestoreCommittedRefreshFailed =
        "LibraryRestoreCommittedRefreshFailed";
    public const string LibraryRestoreBlockedFormat =
        "LibraryRestoreBlockedFormat";
    public const string LibraryRestoreFailedFormat =
        "LibraryRestoreFailedFormat";
    public const string LibraryRestoreFailed = "LibraryRestoreFailed";
    public const string LibraryMissingRemoved = "LibraryMissingRemoved";
    public const string LibraryMissingRemovedRefreshCancelled =
        "LibraryMissingRemovedRefreshCancelled";
    public const string LibraryMissingRemovalCancelled =
        "LibraryMissingRemovalCancelled";
    public const string LibraryMissingRemovedRefreshFailed =
        "LibraryMissingRemovedRefreshFailed";
    public const string LibraryMissingRemovalFailed =
        "LibraryMissingRemovalFailed";
    public const string LibraryBatchUpdatedFormat =
        "LibraryBatchUpdatedFormat";
    public const string LibraryBatchCancelled = "LibraryBatchCancelled";
    public const string LibraryBatchOpenFailed = "LibraryBatchOpenFailed";
    public const string LibraryBatchUndoCompletedFormat =
        "LibraryBatchUndoCompletedFormat";
    public const string LibraryBatchUndoCancelled =
        "LibraryBatchUndoCancelled";
    public const string LibraryBatchUndoFailed = "LibraryBatchUndoFailed";
    public const string LibraryAutomaticRefreshFailedFormat =
        "LibraryAutomaticRefreshFailedFormat";
    public const string LibraryDetailsLoadFailedFormat =
        "LibraryDetailsLoadFailedFormat";
    public const string LibraryQueryChangedSelectionCleared =
        "LibraryQueryChangedSelectionCleared";
    public const string LibraryEmptyResultsDefault =
        "LibraryEmptyResultsDefault";
    public const string LibraryEmptyResultsFiltered =
        "LibraryEmptyResultsFiltered";
    public const string LibraryLoadMoreStale =
        "LibraryLoadMoreStale";
    public const string LibraryLoadMoreFailedFormat =
        "LibraryLoadMoreFailedFormat";
    public const string LibraryBatchErrorVersionConflict =
        "LibraryBatchErrorVersionConflict";
    public const string LibraryBatchErrorSelectionMissing =
        "LibraryBatchErrorSelectionMissing";
    public const string LibraryBatchErrorIncomplete =
        "LibraryBatchErrorIncomplete";
    public const string LibraryMissingErrorRecordMissing =
        "LibraryMissingErrorRecordMissing";
    public const string LibraryMissingErrorReappeared =
        "LibraryMissingErrorReappeared";
    public const string LibraryMissingErrorChanged =
        "LibraryMissingErrorChanged";
    public const string LibraryMissingErrorRootChanged =
        "LibraryMissingErrorRootChanged";
    public const string LibraryMissingErrorPathChanged =
        "LibraryMissingErrorPathChanged";
    public const string LibraryMissingErrorBound = "LibraryMissingErrorBound";
    public const string LibraryMissingErrorPersistence =
        "LibraryMissingErrorPersistence";
    public const string LibraryMissingErrorUnknown =
        "LibraryMissingErrorUnknown";
    public const string LibraryMissingErrorCommitOutcomeUnknown =
        "LibraryMissingErrorCommitOutcomeUnknown";
    public const string LibraryUndoErrorVersionConflict =
        "LibraryUndoErrorVersionConflict";
    public const string LibraryUndoErrorUnavailable =
        "LibraryUndoErrorUnavailable";
    public const string LibraryUndoErrorUnknown = "LibraryUndoErrorUnknown";
    public const string LibraryImportComicFolder =
        "LibraryImportComicFolder";
    public const string LibraryImportComicFolderPickerTitle =
        "LibraryImportComicFolderPickerTitle";
    public const string LibraryImportComicFolderReviewFormat =
        "LibraryImportComicFolderReviewFormat";
    public const string LibraryImportComicFolderTargetFormat =
        "LibraryImportComicFolderTargetFormat";
    public const string LibraryImportComicFolderTargetAvailable =
        "LibraryImportComicFolderTargetAvailable";
    public const string LibraryImportComicFolderTargetConflict =
        "LibraryImportComicFolderTargetConflict";
    public const string LibraryImportComicFolderTargetLabel =
        "LibraryImportComicFolderTargetLabel";
    public const string LibraryImportComicFolderTargetRevalidate =
        "LibraryImportComicFolderTargetRevalidate";
    public const string LibraryImportComicFolderConfirm =
        "LibraryImportComicFolderConfirm";
    public const string LibraryImportComicFolderCancel =
        "LibraryImportComicFolderCancel";
    public const string LibraryImportComicFolderCancelled =
        "LibraryImportComicFolderCancelled";
    public const string LibraryImportComicFolderIdle =
        "LibraryImportComicFolderIdle";
    public const string LibraryImportComicFolderScanActive =
        "LibraryImportComicFolderScanActive";
    public const string LibraryImportComicFolderScanPending =
        "LibraryImportComicFolderScanPending";
    public const string LibraryImportComicFolderBusy =
        "LibraryImportComicFolderBusy";
    public const string LibraryImportComicFolderQueued =
        "LibraryImportComicFolderQueued";
    public const string LibraryImportComicFolderCompleted =
        "LibraryImportComicFolderCompleted";
    public const string LibraryImportComicFolderCleanupPending =
        "LibraryImportComicFolderCleanupPending";
    public const string LibraryImportComicFolderConflict =
        "LibraryImportComicFolderConflict";
    public const string LibraryImportComicFolderPreviewExpired =
        "LibraryImportComicFolderPreviewExpired";
    public const string LibraryImportComicFolderSourceChanged =
        "LibraryImportComicFolderSourceChanged";
    public const string LibraryImportComicFolderNotReady =
        "LibraryImportComicFolderNotReady";
    public const string LibraryImportComicFolderShuttingDown =
        "LibraryImportComicFolderShuttingDown";
    public const string LibraryImportComicFolderFailed =
        "LibraryImportComicFolderFailed";
    public const string LibraryImportComicFolderErrorFormat =
        "LibraryImportComicFolderErrorFormat";
    public const string LibraryImportComicFolderIdentityFormat =
        "LibraryImportComicFolderIdentityFormat";
    public const string LibraryImportComicFolderNotAssigned =
        "LibraryImportComicFolderNotAssigned";
    public const string LibraryImportComicFolderRefreshFailedFormat =
        "LibraryImportComicFolderRefreshFailedFormat";
    public const string LibraryImportComicFolderSourceKindDirectory =
        "LibraryImportComicFolderSourceKindDirectory";
    public const string LibraryImportComicFolderSourceKindCbz =
        "LibraryImportComicFolderSourceKindCbz";
    public const string LibraryImportComicFolderSourceKindUnknown =
        "LibraryImportComicFolderSourceKindUnknown";
    public const string LibrarySoftwareImportButton =
        "LibrarySoftwareImportButton";
    public const string LibrarySoftwareImportUnavailable =
        "LibrarySoftwareImportUnavailable";
    public const string LibrarySoftwareImportCommittedFormat =
        "LibrarySoftwareImportCommittedFormat";
    public const string LibrarySoftwareImportCleanupPendingFormat =
        "LibrarySoftwareImportCleanupPendingFormat";
    public const string LibrarySoftwareImportRefreshFailedFormat =
        "LibrarySoftwareImportRefreshFailedFormat";
    public const string LibrarySoftwareImportCancelled =
        "LibrarySoftwareImportCancelled";
    public const string LibrarySoftwareImportFailedFormat =
        "LibrarySoftwareImportFailedFormat";
    public const string LibrarySoftwareLaunchButton =
        "LibrarySoftwareLaunchButton";
    public const string LibrarySoftwareLaunchUnavailable =
        "LibrarySoftwareLaunchUnavailable";
    public const string LibrarySoftwareLaunchStarted =
        "LibrarySoftwareLaunchStarted";
    public const string LibrarySoftwareLaunchExisting =
        "LibrarySoftwareLaunchExisting";
    public const string LibrarySoftwareLaunchCancelled =
        "LibrarySoftwareLaunchCancelled";
    public const string LibrarySoftwareLaunchChanged =
        "LibrarySoftwareLaunchChanged";
    public const string LibrarySoftwareLaunchFailed =
        "LibrarySoftwareLaunchFailed";
    public const string LibrarySoftwareLaunchReviewButton =
        "LibrarySoftwareLaunchReviewButton";
    public const string LibrarySoftwareLaunchReviewHelp =
        "LibrarySoftwareLaunchReviewHelp";
    public const string LibrarySoftwareLaunchReviewNoSelection =
        "LibrarySoftwareLaunchReviewNoSelection";
    public const string LibrarySoftwareLaunchReviewConfirmedFormat =
        "LibrarySoftwareLaunchReviewConfirmedFormat";
    public const string LibrarySoftwareLaunchReviewFailed =
        "LibrarySoftwareLaunchReviewFailed";
    public const string SoftwareLaunchTitle = "SoftwareLaunchTitle";
    public const string SoftwareLaunchIdentityHeading =
        "SoftwareLaunchIdentityHeading";
    public const string SoftwareLaunchIdentitySpaceNameLabel =
        "SoftwareLaunchIdentitySpaceNameLabel";
    public const string SoftwareLaunchIdentitySpaceIdLabel =
        "SoftwareLaunchIdentitySpaceIdLabel";
    public const string SoftwareLaunchIdentityPackageNameLabel =
        "SoftwareLaunchIdentityPackageNameLabel";
    public const string SoftwareLaunchIdentityPackageFilenameLabel =
        "SoftwareLaunchIdentityPackageFilenameLabel";
    public const string SoftwareLaunchIdentitySelectedEntryLabel =
        "SoftwareLaunchIdentitySelectedEntryLabel";
    public const string SoftwareLaunchIdentityNoEntrySelected =
        "SoftwareLaunchIdentityNoEntrySelected";
    public const string SoftwareLaunchDescription =
        "SoftwareLaunchDescription";
    public const string SoftwareLaunchChoiceLabel =
        "SoftwareLaunchChoiceLabel";
    public const string SoftwareLaunchChoiceNumberFormat =
        "SoftwareLaunchChoiceNumberFormat";
    public const string SoftwareLaunchRefresh = "SoftwareLaunchRefresh";
    public const string SoftwareLaunchStart = "SoftwareLaunchStart";
    public const string SoftwareLaunchClose = "SoftwareLaunchClose";
    public const string SoftwareLaunchLoading = "SoftwareLaunchLoading";
    public const string SoftwareLaunchReady = "SoftwareLaunchReady";
    public const string SoftwareLaunchNoLaunchConfig =
        "SoftwareLaunchNoLaunchConfig";
    public const string SoftwareLaunchSelectionReady =
        "SoftwareLaunchSelectionReady";
    public const string SoftwareLaunchStarting = "SoftwareLaunchStarting";
    public const string SoftwareLaunchStarted = "SoftwareLaunchStarted";
    public const string SoftwareLaunchExisting = "SoftwareLaunchExisting";
    public const string SoftwareLaunchCancelled = "SoftwareLaunchCancelled";
    public const string SoftwareLaunchUnavailable =
        "SoftwareLaunchUnavailable";
    public const string SoftwareLaunchChanged = "SoftwareLaunchChanged";
    public const string SoftwareLaunchInvalidManifest =
        "SoftwareLaunchInvalidManifest";
    public const string SoftwareLaunchFailed = "SoftwareLaunchFailed";
    public const string SoftwareLaunchUnknown = "SoftwareLaunchUnknown";
    public const string SoftwareSourceCleanupTitle =
        "SoftwareSourceCleanupTitle";
    public const string SoftwareSourceCleanupDescription =
        "SoftwareSourceCleanupDescription";
    public const string SoftwareSourceCleanupSourceHeading =
        "SoftwareSourceCleanupSourceHeading";
    public const string SoftwareSourceCleanupSourceFormat =
        "SoftwareSourceCleanupSourceFormat";
    public const string SoftwareSourceCleanupSourceDirectory =
        "SoftwareSourceCleanupSourceDirectory";
    public const string SoftwareSourceCleanupSourceStatsFormat =
        "SoftwareSourceCleanupSourceStatsFormat";
    public const string SoftwareSourceCleanupPublishedHeading =
        "SoftwareSourceCleanupPublishedHeading";
    public const string SoftwareSourceCleanupPublishedFormat =
        "SoftwareSourceCleanupPublishedFormat";
    public const string SoftwareSourceCleanupPublishedAtFormat =
        "SoftwareSourceCleanupPublishedAtFormat";
    public const string SoftwareSourceCleanupIdentityFormat =
        "SoftwareSourceCleanupIdentityFormat";
    public const string SoftwareSourceCleanupDecisionHeading =
        "SoftwareSourceCleanupDecisionHeading";
    public const string SoftwareSourceCleanupDecisionKept =
        "SoftwareSourceCleanupDecisionKept";
    public const string SoftwareSourceCleanupDecisionDeclined =
        "SoftwareSourceCleanupDecisionDeclined";
    public const string SoftwareSourceCleanupKeepExplanation =
        "SoftwareSourceCleanupKeepExplanation";
    public const string SoftwareSourceCleanupKeep =
        "SoftwareSourceCleanupKeep";
    public const string SoftwareSourceCleanupClose =
        "SoftwareSourceCleanupClose";
    public const string SoftwareSourceCleanupWorking =
        "SoftwareSourceCleanupWorking";
    public const string SoftwareSourceCleanupDeclined =
        "SoftwareSourceCleanupDeclined";
    public const string SoftwareSourceCleanupUnknown =
        "SoftwareSourceCleanupUnknown";
    public const string SoftwareSourceCleanupCancelled =
        "SoftwareSourceCleanupCancelled";
    public const string SoftwareImportTitle = "SoftwareImportTitle";
    public const string SoftwareImportDescription =
        "SoftwareImportDescription";
    public const string SoftwareImportTargetSpaceHeading =
        "SoftwareImportTargetSpaceHeading";
    public const string SoftwareImportTargetSpaceNameLabel =
        "SoftwareImportTargetSpaceNameLabel";
    public const string SoftwareImportTargetSpaceIdLabel =
        "SoftwareImportTargetSpaceIdLabel";
    public const string SoftwareImportTargetSpaceHelp =
        "SoftwareImportTargetSpaceHelp";
    public const string SoftwareImportChooseZip =
        "SoftwareImportChooseZip";
    public const string SoftwareImportChooseFolder =
        "SoftwareImportChooseFolder";
    public const string SoftwareImportChooseZipPickerTitle =
        "SoftwareImportChooseZipPickerTitle";
    public const string SoftwareImportChooseFolderPickerTitle =
        "SoftwareImportChooseFolderPickerTitle";
    public const string SoftwareImportChooseSourcePrompt =
        "SoftwareImportChooseSourcePrompt";
    public const string SoftwareImportPreviewHeading =
        "SoftwareImportPreviewHeading";
    public const string SoftwareImportInventoryHeading =
        "SoftwareImportInventoryHeading";
    public const string SoftwareImportInventoryHelp =
        "SoftwareImportInventoryHelp";
    public const string SoftwareImportPreviewSourceFormat =
        "SoftwareImportPreviewSourceFormat";
    public const string SoftwareImportPreviewCountsFormat =
        "SoftwareImportPreviewCountsFormat";
    public const string SoftwareImportPreviewBytesFormat =
        "SoftwareImportPreviewBytesFormat";
    public const string SoftwareImportPreviewInventoryShaFormat =
        "SoftwareImportPreviewInventoryShaFormat";
    public const string SoftwareImportDisplayNameLabel =
        "SoftwareImportDisplayNameLabel";
    public const string SoftwareImportDisplayNamePlaceholder =
        "SoftwareImportDisplayNamePlaceholder";
    public const string SoftwareImportLaunchEntriesHeading =
        "SoftwareImportLaunchEntriesHeading";
    public const string SoftwareCatalogHeading =
        "SoftwareCatalogHeading";
    public const string SoftwareCatalogHelp =
        "SoftwareCatalogHelp";
    public const string SoftwareCatalogLoading =
        "SoftwareCatalogLoading";
    public const string SoftwareCatalogUnavailable =
        "SoftwareCatalogUnavailable";
    public const string SoftwareCatalogSourceChanged =
        "SoftwareCatalogSourceChanged";
    public const string SoftwareCatalogInactive =
        "SoftwareCatalogInactive";
    public const string SoftwareCatalogLimitReached =
        "SoftwareCatalogLimitReached";
    public const string SoftwareCatalogInvalid =
        "SoftwareCatalogInvalid";
    public const string SoftwareCatalogFailed =
        "SoftwareCatalogFailed";
    public const string SoftwareCatalogCountsFormat =
        "SoftwareCatalogCountsFormat";
    public const string SoftwareCatalogDirectory =
        "SoftwareCatalogDirectory";
    public const string SoftwareCatalogFileFormat =
        "SoftwareCatalogFileFormat";
    public const string SoftwareCatalogEntryAccessibleNameFormat =
        "SoftwareCatalogEntryAccessibleNameFormat";
    public const string SoftwareCatalogLaunchEntriesHeading =
        "SoftwareCatalogLaunchEntriesHeading";
    public const string SoftwareCatalogLaunchEntryFormat =
        "SoftwareCatalogLaunchEntryFormat";
    public const string SoftwareCatalogPackageRoot =
        "SoftwareCatalogPackageRoot";
    public const string SoftwareCatalogWorkingDirectoryFormat =
        "SoftwareCatalogWorkingDirectoryFormat";
    public const string SoftwareCatalogEmpty =
        "SoftwareCatalogEmpty";
    public const string SoftwareCatalogSearchNoMatch =
        "SoftwareCatalogSearchNoMatch";
    public const string SoftwareCatalogSearchCountsFormat =
        "SoftwareCatalogSearchCountsFormat";
    public const string SoftwareCatalogLaunchEmpty =
        "SoftwareCatalogLaunchEmpty";
    public const string SoftwareLaunchHistoryHeading =
        "SoftwareLaunchHistoryHeading";
    public const string SoftwareLaunchHistoryHelp =
        "SoftwareLaunchHistoryHelp";
    public const string SoftwareLaunchHistoryEmpty =
        "SoftwareLaunchHistoryEmpty";
    public const string SoftwareLaunchHistoryEmptyFiltered =
        "SoftwareLaunchHistoryEmptyFiltered";
    public const string SoftwareLaunchHistoryUnavailable =
        "SoftwareLaunchHistoryUnavailable";
    public const string SoftwareLaunchHistoryFailed =
        "SoftwareLaunchHistoryFailed";
    public const string SoftwareLaunchHistoryTruncated =
        "SoftwareLaunchHistoryTruncated";
    public const string SoftwareLaunchHistoryEntryFilterHelp =
        "SoftwareLaunchHistoryEntryFilterHelp";
    public const string SoftwareLaunchHistoryFilterSelectedEntry =
        "SoftwareLaunchHistoryFilterSelectedEntry";
    public const string SoftwareLaunchHistoryShowAllEntries =
        "SoftwareLaunchHistoryShowAllEntries";
    public const string SoftwareLaunchHistoryStatusLabel =
        "SoftwareLaunchHistoryStatusLabel";
    public const string SoftwareLaunchHistoryStatusHelp =
        "SoftwareLaunchHistoryStatusHelp";
    public const string SoftwareLaunchHistoryStatusAll =
        "SoftwareLaunchHistoryStatusAll";
    public const string SoftwareLaunchHistoryApplyStatus =
        "SoftwareLaunchHistoryApplyStatus";
    public const string SoftwareLaunchHistoryShowAllStatuses =
        "SoftwareLaunchHistoryShowAllStatuses";
    public const string SoftwareLaunchHistoryEntryAndStatusFilterFormat =
        "SoftwareLaunchHistoryEntryAndStatusFilterFormat";
    public const string SoftwareLaunchHistoryWholePackageStatusFilterFormat =
        "SoftwareLaunchHistoryWholePackageStatusFilterFormat";
    public const string SoftwareLaunchHistoryEntryFilterFormat =
        "SoftwareLaunchHistoryEntryFilterFormat";
    public const string SoftwareLaunchHistoryAllEntriesFormat =
        "SoftwareLaunchHistoryAllEntriesFormat";
    public const string SoftwareLaunchHistoryRefresh =
        "SoftwareLaunchHistoryRefresh";
    public const string SoftwareLaunchHistoryLoadMore =
        "SoftwareLaunchHistoryLoadMore";
    public const string SoftwareLaunchHistoryLoading =
        "SoftwareLaunchHistoryLoading";
    public const string SoftwareLaunchHistoryEntryFormat =
        "SoftwareLaunchHistoryEntryFormat";
    public const string SoftwareLaunchHistoryUpdatedFormat =
        "SoftwareLaunchHistoryUpdatedFormat";
    public const string SoftwareLaunchHistoryIdFormat =
        "SoftwareLaunchHistoryIdFormat";
    public const string SoftwareLaunchHistoryAccessibleFormat =
        "SoftwareLaunchHistoryAccessibleFormat";
    public const string SoftwareLaunchHistoryStateStarting =
        "SoftwareLaunchHistoryStateStarting";
    public const string SoftwareLaunchHistoryStateCreatedSuspended =
        "SoftwareLaunchHistoryStateCreatedSuspended";
    public const string SoftwareLaunchHistoryStateRunning =
        "SoftwareLaunchHistoryStateRunning";
    public const string SoftwareLaunchHistoryStateUnknown =
        "SoftwareLaunchHistoryStateUnknown";
    public const string SoftwareLaunchHistoryStateExited =
        "SoftwareLaunchHistoryStateExited";
    public const string SoftwareLaunchHistoryStateNotStarted =
        "SoftwareLaunchHistoryStateNotStarted";
    public const string SoftwareImportRecordHeading =
        "SoftwareImportRecordHeading";
    public const string SoftwareImportRecordHelp =
        "SoftwareImportRecordHelp";
    public const string SoftwareImportRecordAction =
        "SoftwareImportRecordAction";
    public const string SoftwareImportRecordLoading =
        "SoftwareImportRecordLoading";
    public const string SoftwareImportRecordUnavailable =
        "SoftwareImportRecordUnavailable";
    public const string SoftwareImportRecordNotFound =
        "SoftwareImportRecordNotFound";
    public const string SoftwareImportRecordIdentityMismatch =
        "SoftwareImportRecordIdentityMismatch";
    public const string SoftwareImportRecordFailed =
        "SoftwareImportRecordFailed";
    public const string SoftwareImportRecordCancelled =
        "SoftwareImportRecordCancelled";
    public const string SoftwareImportRecordOperationFormat =
        "SoftwareImportRecordOperationFormat";
    public const string SoftwareImportRecordSourceFormat =
        "SoftwareImportRecordSourceFormat";
    public const string SoftwareImportRecordSourceDirectory =
        "SoftwareImportRecordSourceDirectory";
    public const string SoftwareImportRecordSourceZip =
        "SoftwareImportRecordSourceZip";
    public const string SoftwareImportRecordSourceUnknown =
        "SoftwareImportRecordSourceUnknown";
    public const string SoftwareImportRecordAccessibleFormat =
        "SoftwareImportRecordAccessibleFormat";
    public const string SoftwareCatalogLoadMore =
        "SoftwareCatalogLoadMore";
    public const string SoftwareImportLaunchEntriesHelp =
        "SoftwareImportLaunchEntriesHelp";
    public const string SoftwareImportAddLaunchEntry =
        "SoftwareImportAddLaunchEntry";
    public const string SoftwareImportRemoveLaunchEntry =
        "SoftwareImportRemoveLaunchEntry";
    public const string SoftwareImportLaunchFileLabel =
        "SoftwareImportLaunchFileLabel";
    public const string SoftwareImportLaunchCandidateSearchLabel =
        "SoftwareImportLaunchCandidateSearchLabel";
    public const string SoftwareImportLaunchCandidateSearchPlaceholder =
        "SoftwareImportLaunchCandidateSearchPlaceholder";
    public const string SoftwareImportClearLaunchCandidateSearch =
        "SoftwareImportClearLaunchCandidateSearch";
    public const string SoftwareImportShowAllLaunchCandidates =
        "SoftwareImportShowAllLaunchCandidates";
    public const string SoftwareImportLaunchCandidateListLabel =
        "SoftwareImportLaunchCandidateListLabel";
    public const string SoftwareImportLaunchCandidateSelect =
        "SoftwareImportLaunchCandidateSelect";
    public const string SoftwareImportLaunchNoSelectedFile =
        "SoftwareImportLaunchNoSelectedFile";
    public const string SoftwareImportLaunchSelectedFileFormat =
        "SoftwareImportLaunchSelectedFileFormat";
    public const string SoftwareImportLaunchSelectedFileExecutableHint =
        "SoftwareImportLaunchSelectedFileExecutableHint";
    public const string SoftwareImportLaunchSelectedFileNonExecutableHint =
        "SoftwareImportLaunchSelectedFileNonExecutableHint";
    public const string SoftwareImportLaunchSelectedFileMissingHint =
        "SoftwareImportLaunchSelectedFileMissingHint";
    public const string SoftwareImportLaunchCandidateCountFormat =
        "SoftwareImportLaunchCandidateCountFormat";
    public const string SoftwareImportLaunchCandidateEmptyNoFiles =
        "SoftwareImportLaunchCandidateEmptyNoFiles";
    public const string SoftwareImportLaunchCandidateEmptyNoExecutables =
        "SoftwareImportLaunchCandidateEmptyNoExecutables";
    public const string SoftwareImportLaunchCandidateEmptyNoMatches =
        "SoftwareImportLaunchCandidateEmptyNoMatches";
    public const string SoftwareImportArgumentsLabel =
        "SoftwareImportArgumentsLabel";
    public const string SoftwareImportArgumentsPlaceholder =
        "SoftwareImportArgumentsPlaceholder";
    public const string SoftwareImportWorkingDirectoryLabel =
        "SoftwareImportWorkingDirectoryLabel";
    public const string SoftwareImportWorkingDirectoryPlaceholder =
        "SoftwareImportWorkingDirectoryPlaceholder";
    public const string SoftwareImportNoLaunchEntries =
        "SoftwareImportNoLaunchEntries";
    public const string SoftwareImportSubmit = "SoftwareImportSubmit";
    public const string SoftwareImportQuery = "SoftwareImportQuery";
    public const string SoftwareImportClose = "SoftwareImportClose";
    public const string SoftwareImportBusy = "SoftwareImportBusy";
    public const string SoftwareImportCancelling =
        "SoftwareImportCancelling";
    public const string SoftwareImportCancelled =
        "SoftwareImportCancelled";
    public const string SoftwareImportKeepDraft =
        "SoftwareImportKeepDraft";
    public const string SoftwareImportReplaceDraft =
        "SoftwareImportReplaceDraft";
    public const string SoftwareImportDraftRetained =
        "SoftwareImportDraftRetained";
    public const string SoftwareImportConfirmRetained =
        "SoftwareImportConfirmRetained";
    public const string SoftwareImportReviewReplacementFormat =
        "SoftwareImportReviewReplacementFormat";
    public const string SoftwareImportPreviewLoading =
        "SoftwareImportPreviewLoading";
    public const string SoftwareImportPreviewReady =
        "SoftwareImportPreviewReady";
    public const string SoftwareImportShuttingDown =
        "SoftwareImportShuttingDown";
    public const string SoftwareImportInvalid = "SoftwareImportInvalid";
    public const string SoftwareImportUnsupported =
        "SoftwareImportUnsupported";
    public const string SoftwareImportUnknown = "SoftwareImportUnknown";
    public const string SoftwareImportFailed = "SoftwareImportFailed";
    public const string SoftwareImportRecoveryRequired =
        "SoftwareImportRecoveryRequired";
    public const string SoftwareImportPreviewFailedFormat =
        "SoftwareImportPreviewFailedFormat";
    public const string SoftwareImportImportFailedFormat =
        "SoftwareImportImportFailedFormat";
    public const string SoftwareImportFailureDetailFormat =
        "SoftwareImportFailureDetailFormat";
    public const string SoftwareImportCommittedFormat =
        "SoftwareImportCommittedFormat";
    public const string SoftwareImportCommittedCleanupFormat =
        "SoftwareImportCommittedCleanupFormat";
    public const string SoftwareImportOperationFormat =
        "SoftwareImportOperationFormat";
    public const string SoftwareImportValidationDisplayName =
        "SoftwareImportValidationDisplayName";
    public const string SoftwareImportValidationLaunchFile =
        "SoftwareImportValidationLaunchFile";
    public const string SoftwareImportValidationWorkingDirectory =
        "SoftwareImportValidationWorkingDirectory";
    public const string SoftwareImportValidationArguments =
        "SoftwareImportValidationArguments";
    public const string SoftwareImportValidationTooMany =
        "SoftwareImportValidationTooMany";
    public const string SoftwareImportDefaultDisplayName =
        "SoftwareImportDefaultDisplayName";
    public const string SoftwareImportSourceKindZip =
        "SoftwareImportSourceKindZip";
    public const string SoftwareImportSourceKindDirectory =
        "SoftwareImportSourceKindDirectory";
    public const string SoftwareImportSourceKindUnknown =
        "SoftwareImportSourceKindUnknown";
    public const string ComicReaderAcceptMapping =
        "ComicReaderAcceptMapping";
    public const string ComicReaderMappingPreviousPageFormat =
        "ComicReaderMappingPreviousPageFormat";
    public const string ComicReaderMappingPreviousPageUnknownFormat =
        "ComicReaderMappingPreviousPageUnknownFormat";
    public const string ComicReaderMappingPreviousPageIdFormat =
        "ComicReaderMappingPreviousPageIdFormat";
    public const string ComicReaderMappingCandidateFormat =
        "ComicReaderMappingCandidateFormat";
    public const string ComicReaderMappingCandidateUnknownFormat =
        "ComicReaderMappingCandidateUnknownFormat";
    public const string ComicReaderBookmarkDeleted =
        "ComicReaderBookmarkDeleted";
    public const string ComicReaderBookmarkDeleteTitle =
        "ComicReaderBookmarkDeleteTitle";
    public const string ComicReaderBookmarkDeleteConfirmationFormat =
        "ComicReaderBookmarkDeleteConfirmationFormat";
    public const string ComicReaderBookmarkDeleteConfirm =
        "ComicReaderBookmarkDeleteConfirm";
    public const string ComicReaderBookmarkDeleteDialogName =
        "ComicReaderBookmarkDeleteDialogName";
    public const string ComicReaderBookmarkDeleteUnavailable =
        "ComicReaderBookmarkDeleteUnavailable";
    public const string ComicReaderUnknownVolumeName =
        "ComicReaderUnknownVolumeName";
    public const string ComicReaderBookmarkRenamed =
        "ComicReaderBookmarkRenamed";
    public const string ComicReaderBookmarkLabelPlaceholder =
        "ComicReaderBookmarkLabelPlaceholder";
    public const string ComicReaderBookmarkLabelTooLong =
        "ComicReaderBookmarkLabelTooLong";
    public const string ComicReaderBookmarkReopenRequired =
        "ComicReaderBookmarkReopenRequired";
    public const string ComicReaderBookmarkPositionRestoreFailed =
        "ComicReaderBookmarkPositionRestoreFailed";
    public const string ComicReaderBookmarkPositionNotReady =
        "ComicReaderBookmarkPositionNotReady";
    public const string ComicReaderBookmarkSaved =
        "ComicReaderBookmarkSaved";
    public const string ComicReaderBookmarksHeading =
        "ComicReaderBookmarksHeading";
    public const string ComicReaderBookmarkFilterPlaceholder =
        "ComicReaderBookmarkFilterPlaceholder";
    public const string ComicReaderClearBookmarkFilter =
        "ComicReaderClearBookmarkFilter";
    public const string ComicReaderNoMatchingBookmarks =
        "ComicReaderNoMatchingBookmarks";
    public const string ComicReaderBookmarkPagePositionFormat =
        "ComicReaderBookmarkPagePositionFormat";
    public const string ComicReaderBookmarkPagePositionUnknown =
        "ComicReaderBookmarkPagePositionUnknown";
    public const string ComicReaderBookmarkPageOffsetTop =
        "ComicReaderBookmarkPageOffsetTop";
    public const string ComicReaderBookmarkPageOffsetApproxFormat =
        "ComicReaderBookmarkPageOffsetApproxFormat";
    public const string ComicReaderBookmarkPageOffsetUnknown =
        "ComicReaderBookmarkPageOffsetUnknown";
    public const string ComicReaderBookmarkAccessibleNameFormat =
        "ComicReaderBookmarkAccessibleNameFormat";
    public const string
        ComicReaderBookmarkAccessibleNameWithoutPageOffsetFormat =
            "ComicReaderBookmarkAccessibleNameWithoutPageOffsetFormat";
    public const string ComicReaderConfirmWeakMappings =
        "ComicReaderConfirmWeakMappings";
    public const string ComicReaderCustomOrderApplied =
        "ComicReaderCustomOrderApplied";
    public const string ComicReaderOrderUnchanged =
        "ComicReaderOrderUnchanged";
    public const string ComicReaderDefaultBookmarkLabel =
        "ComicReaderDefaultBookmarkLabel";
    public const string ComicReaderDeleteBookmark =
        "ComicReaderDeleteBookmark";
    public const string ComicReaderDragDropHint =
        "ComicReaderDragDropHint";
    public const string ComicReaderRenameBookmark =
        "ComicReaderRenameBookmark";
    public const string ComicReaderRenameBookmarkLabelPlaceholder =
        "ComicReaderRenameBookmarkLabelPlaceholder";
    public const string ComicReaderErrorFormat = "ComicReaderErrorFormat";
    public const string ComicReaderGoToBookmark =
        "ComicReaderGoToBookmark";
    public const string ComicReaderPreviousBookmark =
        "ComicReaderPreviousBookmark";
    public const string ComicReaderNextBookmark =
        "ComicReaderNextBookmark";
    public const string ComicReaderBookmarkNavigationHelp =
        "ComicReaderBookmarkNavigationHelp";
    public const string ComicReaderBookmarkSelectionPositionFormat =
        "ComicReaderBookmarkSelectionPositionFormat";
    public const string ComicReaderBookmarkDraftBlocksNavigation =
        "ComicReaderBookmarkDraftBlocksNavigation";
    public const string ComicReaderBookmarkUnavailableNavigation =
        "ComicReaderBookmarkUnavailableNavigation";
    public const string ComicReaderGoToPage = "ComicReaderGoToPage";
    public const string ComicReaderMappingIncomplete =
        "ComicReaderMappingIncomplete";
    public const string ComicReaderLoadMoreMappings =
        "ComicReaderLoadMoreMappings";
    public const string ComicReaderLoading = "ComicReaderLoading";
    public const string ComicReaderMapPreviousOrder =
        "ComicReaderMapPreviousOrder";
    public const string ComicReaderMetadataUnavailable =
        "ComicReaderMetadataUnavailable";
    public const string ComicReaderMovePageDown =
        "ComicReaderMovePageDown";
    public const string ComicReaderMovePageUp = "ComicReaderMovePageUp";
    public const string ComicReaderMoveAfter = "ComicReaderMoveAfter";
    public const string ComicReaderMoveBefore = "ComicReaderMoveBefore";
    public const string ComicReaderMoveTargetPlaceholder =
        "ComicReaderMoveTargetPlaceholder";
    public const string ComicReaderNaturalOrderRestored =
        "ComicReaderNaturalOrderRestored";
    public const string ComicReaderNeedsReconcile =
        "ComicReaderNeedsReconcile";
    public const string ComicReaderNextPage = "ComicReaderNextPage";
    public const string ComicReaderNotFound = "ComicReaderNotFound";
    public const string ComicReaderOpenFailed = "ComicReaderOpenFailed";
    public const string ComicReaderPageImageUnavailable =
        "ComicReaderPageImageUnavailable";
    public const string ComicReaderOperationCancelled =
        "ComicReaderOperationCancelled";
    public const string ComicReaderOperationFailed =
        "ComicReaderOperationFailed";
    public const string ComicReaderOrderCustom = "ComicReaderOrderCustom";
    public const string ComicReaderOrderFormat = "ComicReaderOrderFormat";
    public const string ComicReaderOrderNatural = "ComicReaderOrderNatural";
    public const string ComicReaderOrderSource = "ComicReaderOrderSource";
    public const string ComicReaderOrderUnknown = "ComicReaderOrderUnknown";
    public const string ComicReaderPageFormat = "ComicReaderPageFormat";
    public const string ComicReaderPageIdentityFormat =
        "ComicReaderPageIdentityFormat";
    public const string ComicReaderPageNotFound =
        "ComicReaderPageNotFound";
    public const string ComicReaderPageRangeStart =
        "ComicReaderPageRangeStart";
    public const string ComicReaderPageRangeEnd =
        "ComicReaderPageRangeEnd";
    public const string ComicReaderPageRangeApply =
        "ComicReaderPageRangeApply";
    public const string ComicReaderPageRangeInvalidFormat =
        "ComicReaderPageRangeInvalidFormat";
    public const string ComicReaderPagesHeading =
        "ComicReaderPagesHeading";
    public const string ComicReaderNoSelection =
        "ComicReaderNoSelection";
    public const string ComicReaderPageAccessibleNameFormat =
        "ComicReaderPageAccessibleNameFormat";
    public const string ComicReaderPageSelectedSuffix =
        "ComicReaderPageSelectedSuffix";
    public const string ComicReaderExpand = "ComicReaderExpand";
    public const string ComicReaderExpandedHeading =
        "ComicReaderExpandedHeading";
    public const string ComicReaderCloseExpanded =
        "ComicReaderCloseExpanded";
    public const string ComicEditorFallbackName =
        "ComicEditorFallbackName";
    public const string ComicEditorWindowTitleFormat =
        "ComicEditorWindowTitleFormat";
    public const string ComicEditorWindowDescription =
        "ComicEditorWindowDescription";
    public const string ComicEditorAnotherOpen = "ComicEditorAnotherOpen";
    public const string ComicEditorSourceChanged =
        "ComicEditorSourceChanged";
    public const string ComicEditorCloseFailed =
        "ComicEditorCloseFailed";
    public const string ComicReaderWriterUnavailable =
        "ComicReaderWriterUnavailable";
    public const string ComicReaderStartReading =
        "ComicReaderStartReading";
    public const string ComicReaderContinueReading =
        "ComicReaderContinueReading";
    public const string ComicReaderNoSavedPosition =
        "ComicReaderNoSavedPosition";
    public const string ComicReaderSavedPositionFormat =
        "ComicReaderSavedPositionFormat";
    public const string ComicReaderSavedPositionUnknown =
        "ComicReaderSavedPositionUnknown";
    public const string ComicReaderWindowTitleFormat =
        "ComicReaderWindowTitleFormat";
    public const string ComicReaderWindowDescription =
        "ComicReaderWindowDescription";
    public const string ComicReaderAnotherWindowOpen =
        "ComicReaderAnotherWindowOpen";
    public const string ComicReaderWindowSourceChanged =
        "ComicReaderWindowSourceChanged";
    public const string ComicReaderWindowUnavailable =
        "ComicReaderWindowUnavailable";
    public const string ComicReaderWindowCloseFailed =
        "ComicReaderWindowCloseFailed";
    public const string ReadingProgressWindowTitle =
        "ReadingProgressWindowTitle";
    public const string ReadingProgressWindowOpenFailed =
        "ReadingProgressWindowOpenFailed";
    public const string ReadingProgressWindowOpenCleanupFailed =
        "ReadingProgressWindowOpenCleanupFailed";
    public const string ReadingProgressPageRangeFormat =
        "ReadingProgressPageRangeFormat";
    public const string ReadingProgressPageFormat =
        "ReadingProgressPageFormat";
    public const string ReadingProgressChapterFormat =
        "ReadingProgressChapterFormat";
    public const string ReadingProgressKindComics =
        "ReadingProgressKindComics";
    public const string ReadingProgressKindEBooks =
        "ReadingProgressKindEBooks";
    public const string ReadingProgressSearchLabel =
        "ReadingProgressSearchLabel";
    public const string ReadingProgressSearchPlaceholder =
        "ReadingProgressSearchPlaceholder";
    public const string ReadingProgressSearchButtonText =
        "ReadingProgressSearchButtonText";
    public const string ReadingProgressClearSearchButtonText =
        "ReadingProgressClearSearchButtonText";
    public const string ReadingProgressSearchResultsFormat =
        "ReadingProgressSearchResultsFormat";
    public const string ReadingProgressComicEmpty =
        "ReadingProgressComicEmpty";
    public const string ReadingProgressEBookEmpty =
        "ReadingProgressEBookEmpty";
    public const string ReadingProgressComicSearchEmpty =
        "ReadingProgressComicSearchEmpty";
    public const string ReadingProgressEBookSearchEmpty =
        "ReadingProgressEBookSearchEmpty";
    public const string ReadingProgressPdfKind =
        "ReadingProgressPdfKind";
    public const string ReadingProgressEpubKind =
        "ReadingProgressEpubKind";
    public const string ReadingProgressSavedAtFormat =
        "ReadingProgressSavedAtFormat";
    public const string ReadingProgressItemAccessibleNameFormat =
        "ReadingProgressItemAccessibleNameFormat";
    public const string ReadingProgressPageEmpty =
        "ReadingProgressPageEmpty";
    public const string ReadingProgressRetryPageFormat = "ReadingProgressRetryPageFormat";
    public const string ReadingProgressSearchLoadFailedFormat = "ReadingProgressSearchLoadFailedFormat";
    public const string ReadingProgressLoadFailed =
        "ReadingProgressLoadFailed";
    public const string ReadingProgressSourceChanged =
        "ReadingProgressSourceChanged";
    public const string ReadingProgressContinueFailed =
        "ReadingProgressContinueFailed";
    public const string ReadingProgressShowInLibrarySucceeded =
        "ReadingProgressShowInLibrarySucceeded";
    public const string ReadingProgressShowInLibrarySourceChanged =
        "ReadingProgressShowInLibrarySourceChanged";
    public const string ReadingProgressShowInLibraryUnavailable =
        "ReadingProgressShowInLibraryUnavailable";
    public const string ReadingProgressShowInLibrarySuperseded =
        "ReadingProgressShowInLibrarySuperseded";
    public const string ReadingProgressShowInLibraryShuttingDown =
        "ReadingProgressShowInLibraryShuttingDown";
    public const string ReadingProgressShowInLibraryPresentationFailed =
        "ReadingProgressShowInLibraryPresentationFailed";
    public const string ReadingProgressShowInLibraryForegroundFailed =
        "ReadingProgressShowInLibraryForegroundFailed";
    public const string ReadingProgressShowInLibraryFailed =
        "ReadingProgressShowInLibraryFailed";
    public const string ReadingProgressOpenCancelled =
        "ReadingProgressOpenCancelled";
    public const string ReadingProgressCloseFailed =
        "ReadingProgressCloseFailed";
    public const string ReadingProgressRefreshCompletedFormat =
        "ReadingProgressRefreshCompletedFormat";
    public const string EBookReaderOpening = "EBookReaderOpening";
    public const string EBookReaderPdfOpening =
        "EBookReaderPdfOpening";
    public const string EBookReaderEpubOpening =
        "EBookReaderEpubOpening";
    public const string EBookReaderSourceUnavailable =
        "EBookReaderSourceUnavailable";
    public const string EBookReaderSourceChanged =
        "EBookReaderSourceChanged";
    public const string EBookReaderInvalidDocument =
        "EBookReaderInvalidDocument";
    public const string EBookReaderUnavailable =
        "EBookReaderUnavailable";
    public const string EBookReaderPageFailed =
        "EBookReaderPageFailed";
    public const string EBookReaderChapterFailed =
        "EBookReaderChapterFailed";
    public const string EBookReaderOpenFailed =
        "EBookReaderOpenFailed";
    public const string EBookReaderPdfZoomPercentFormat =
        "EBookReaderPdfZoomPercentFormat";
    public const string EBookReaderPdfZoomValueAccessibleFormat =
        "EBookReaderPdfZoomValueAccessibleFormat";
    public const string EBookReaderPdfZoomRejectedFormat =
        "EBookReaderPdfZoomRejectedFormat";
    public const string EBookReaderPdfFitWidthAppliedFormat =
        "EBookReaderPdfFitWidthAppliedFormat";
    public const string EBookReaderPdfFitWidthLimitedFormat =
        "EBookReaderPdfFitWidthLimitedFormat";
    public const string EBookReaderPdfFitWidthFailedFormat =
        "EBookReaderPdfFitWidthFailedFormat";
    public const string EBookReaderPdfFitWidthUnavailable =
        "EBookReaderPdfFitWidthUnavailable";
    public const string EBookReaderPdfFitPageAppliedFormat =
        "EBookReaderPdfFitPageAppliedFormat";
    public const string EBookReaderPdfFitPageLimitedFormat =
        "EBookReaderPdfFitPageLimitedFormat";
    public const string EBookReaderPdfFitPageFailedFormat =
        "EBookReaderPdfFitPageFailedFormat";
    public const string EBookReaderPdfFitPageUnavailable =
        "EBookReaderPdfFitPageUnavailable";
    public const string EBookReaderPdfRotationAngleFormat =
        "EBookReaderPdfRotationAngleFormat";
    public const string EBookReaderPdfRotationAccessibleFormat =
        "EBookReaderPdfRotationAccessibleFormat";
    public const string EBookReaderPdfRotationHelpText =
        "EBookReaderPdfRotationHelpText";
    public const string EBookReaderPdfRotationResetHelpText =
        "EBookReaderPdfRotationResetHelpText";
    public const string EBookReaderPdfRotationUnavailable =
        "EBookReaderPdfRotationUnavailable";
    public const string EBookReaderPdfRotationRestoreFailedFormat =
        "EBookReaderPdfRotationRestoreFailedFormat";
    public const string EBookReaderPagePositionFormat =
        "EBookReaderPagePositionFormat";
    public const string EBookReaderChapterPositionFormat =
        "EBookReaderChapterPositionFormat";
    public const string EBookReaderPreviousPage =
        "EBookReaderPreviousPage";
    public const string EBookReaderNextPage =
        "EBookReaderNextPage";
    public const string EBookReaderPreviousChapter =
        "EBookReaderPreviousChapter";
    public const string EBookReaderNextChapter =
        "EBookReaderNextChapter";
    public const string EBookReaderPreviousPageName =
        "EBookReaderPreviousPageName";
    public const string EBookReaderNextPageName =
        "EBookReaderNextPageName";
    public const string EBookReaderPreviousChapterName =
        "EBookReaderPreviousChapterName";
    public const string EBookReaderNextChapterName =
        "EBookReaderNextChapterName";
    public const string EBookReaderPreviousNavigationHelpText =
        "EBookReaderPreviousNavigationHelpText";
    public const string EBookReaderNextNavigationHelpText =
        "EBookReaderNextNavigationHelpText";
    public const string EBookReaderChapterUnsupported =
        "EBookReaderChapterUnsupported";
    public const string EBookReaderChapterNoText =
        "EBookReaderChapterNoText";
    public const string EBookReaderChapterInvalid =
        "EBookReaderChapterInvalid";
    public const string EBookReaderChapterBudget =
        "EBookReaderChapterBudget";
    public const string EBookReaderChapterSearchNoMatch =
        "EBookReaderChapterSearchNoMatch";
    public const string EBookReaderChapterSearchMatchFormat =
        "EBookReaderChapterSearchMatchFormat";
    public const string EBookReaderChapterSearchLimitedFormat =
        "EBookReaderChapterSearchLimitedFormat";
    public const string EBookReaderBookSearchSearching =
        "EBookReaderBookSearchSearching";
    public const string EBookReaderBookSearchNoMatchFormat =
        "EBookReaderBookSearchNoMatchFormat";
    public const string EBookReaderBookSearchMatchFormat =
        "EBookReaderBookSearchMatchFormat";
    public const string EBookReaderBookSearchLimitedSuffix =
        "EBookReaderBookSearchLimitedSuffix";
    public const string EBookReaderBookSearchFailed =
        "EBookReaderBookSearchFailed";
    public const string EBookReaderBookSearchStaleResult =
        "EBookReaderBookSearchStaleResult";
    public const string EBookReaderBookSearchHitPositionFormat =
        "EBookReaderBookSearchHitPositionFormat";
    public const string EBookReaderBookSearchHitAccessibleFormat =
        "EBookReaderBookSearchHitAccessibleFormat";
    public const string EBookReaderBookSearchReturnActionFormat =
        "EBookReaderBookSearchReturnActionFormat";
    public const string EBookReaderBookSearchReturnFailed =
        "EBookReaderBookSearchReturnFailed";
    public const string EBookReaderBookSearchReturnSelectionUnavailable =
        "EBookReaderBookSearchReturnSelectionUnavailable";
    public const string EBookReaderTocMissing =
        "EBookReaderTocMissing";
    public const string EBookReaderTocInvalid =
        "EBookReaderTocInvalid";
    public const string EBookReaderTocNoSupportedTargets =
        "EBookReaderTocNoSupportedTargets";
    public const string EBookReaderTocFragmentChapterOnly =
        "EBookReaderTocFragmentChapterOnly";
    public const string EBookReaderTocFragmentLocated =
        "EBookReaderTocFragmentLocated";
    public const string EBookReaderTocFragmentUnavailable =
        "EBookReaderTocFragmentUnavailable";
    public const string EBookReaderTocFilterCountFormat =
        "EBookReaderTocFilterCountFormat";
    public const string EBookReaderTocFilterTooLongFormat =
        "EBookReaderTocFilterTooLongFormat";
    public const string EBookReaderTocEntryIdentityFormat =
        "EBookReaderTocEntryIdentityFormat";
    public const string EBookReaderTocEntryAccessibleFormat =
        "EBookReaderTocEntryAccessibleFormat";
    public const string EBookReaderNavigationPageFormat =
        "EBookReaderNavigationPageFormat";
    public const string EBookReaderNavigationChapterFormat =
        "EBookReaderNavigationChapterFormat";
    public const string EBookReaderNavigationPageAction =
        "EBookReaderNavigationPageAction";
    public const string EBookReaderNavigationChapterAction =
        "EBookReaderNavigationChapterAction";
    public const string EBookReaderNavigationPageAccessibleFormat =
        "EBookReaderNavigationPageAccessibleFormat";
    public const string EBookReaderNavigationChapterAccessibleFormat =
        "EBookReaderNavigationChapterAccessibleFormat";
    public const string EBookReaderNavigationInvalidFormat =
        "EBookReaderNavigationInvalidFormat";
    public const string EBookReaderBookmarkSaved =
        "EBookReaderBookmarkSaved";
    public const string EBookReaderBookmarkDeleted =
        "EBookReaderBookmarkDeleted";
    public const string EBookReaderBookmarkRenamed =
        "EBookReaderBookmarkRenamed";
    public const string EBookReaderBookmarkRenameConflict =
        "EBookReaderBookmarkRenameConflict";
    public const string EBookReaderBookmarkDeleteTitle =
        "EBookReaderBookmarkDeleteTitle";
    public const string EBookReaderBookmarkDeleteConfirmationFormat =
        "EBookReaderBookmarkDeleteConfirmationFormat";
    public const string EBookReaderBookmarkDeleteConfirm =
        "EBookReaderBookmarkDeleteConfirm";
    public const string EBookReaderBookmarkDeleteConflict =
        "EBookReaderBookmarkDeleteConflict";
    public const string EBookReaderBookmarkDeleteDialogName =
        "EBookReaderBookmarkDeleteDialogName";
    public const string EBookReaderBookmarkUnavailable =
        "EBookReaderBookmarkUnavailable";
    public const string EBookReaderBookmarkFull =
        "EBookReaderBookmarkFull";
    public const string EBookReaderBookmarkRefreshFailed =
        "EBookReaderBookmarkRefreshFailed";
    public const string EBookReaderBookmarkPersistenceFailed =
        "EBookReaderBookmarkPersistenceFailed";
    public const string EBookReaderBookmarkAccessibleNameFormat =
        "EBookReaderBookmarkAccessibleNameFormat";
    public const string EBookReaderBookmarkFilterSummaryFormat =
        "EBookReaderBookmarkFilterSummaryFormat";
    public const string EBookReaderBookmarkFilterNoMatches =
        "EBookReaderBookmarkFilterNoMatches";
    public const string EBookReaderBookmarkFilterTooLongFormat =
        "EBookReaderBookmarkFilterTooLongFormat";
    public const string EBookReaderBookmarkSelectionInvalid =
        "EBookReaderBookmarkSelectionInvalid";
    public const string EBookReaderBookmarkSelectionUnavailable =
        "EBookReaderBookmarkSelectionUnavailable";
    public const string EBookReaderBookmarkSelectionRestored =
        "EBookReaderBookmarkSelectionRestored";
    public const string EBookReaderBookmarkSelectionPositionFormat =
        "EBookReaderBookmarkSelectionPositionFormat";
    public const string EBookReaderPreviousBookmark =
        "EBookReaderPreviousBookmark";
    public const string EBookReaderNextBookmark =
        "EBookReaderNextBookmark";
    public const string EBookReaderBookmarkNavigationHelp =
        "EBookReaderBookmarkNavigationHelp";
    public const string
        EBookReaderBookmarkNavigationSelectionPositionFormat =
        "EBookReaderBookmarkNavigationSelectionPositionFormat";
    public const string EBookBookmarkSearchHeading =
        "EBookBookmarkSearchHeading";
    public const string EBookBookmarkSearchPlaceholder =
        "EBookBookmarkSearchPlaceholder";
    public const string EBookBookmarkSearchBoxAutomationName =
        "EBookBookmarkSearchBoxAutomationName";
    public const string EBookBookmarkSearchAction =
        "EBookBookmarkSearchAction";
    public const string EBookBookmarkSearchCancel =
        "EBookBookmarkSearchCancel";
    public const string EBookBookmarkSearchClear =
        "EBookBookmarkSearchClear";
    public const string EBookBookmarkSearchInvalid =
        "EBookBookmarkSearchInvalid";
    public const string EBookBookmarkSearchSearching =
        "EBookBookmarkSearchSearching";
    public const string EBookBookmarkSearchNoBookmarks =
        "EBookBookmarkSearchNoBookmarks";
    public const string EBookBookmarkSearchNoMatch =
        "EBookBookmarkSearchNoMatch";
    public const string EBookBookmarkSearchMatchFormat =
        "EBookBookmarkSearchMatchFormat";
    public const string EBookBookmarkSearchLimitedSuffix =
        "EBookBookmarkSearchLimitedSuffix";
    public const string EBookBookmarkSearchMoreSuffix =
        "EBookBookmarkSearchMoreSuffix";
    public const string EBookBookmarkSearchPageLoading =
        "EBookBookmarkSearchPageLoading";
    public const string EBookBookmarkSearchPagePositionFormat =
        "EBookBookmarkSearchPagePositionFormat";
    public const string EBookBookmarkSearchPreviousPage =
        "EBookBookmarkSearchPreviousPage";
    public const string EBookBookmarkSearchPreviousPageAccessible =
        "EBookBookmarkSearchPreviousPageAccessible";
    public const string EBookBookmarkSearchNextPage =
        "EBookBookmarkSearchNextPage";
    public const string EBookBookmarkSearchNextPageAccessible =
        "EBookBookmarkSearchNextPageAccessible";
    public const string EBookBookmarkSearchFailed =
        "EBookBookmarkSearchFailed";
    public const string EBookBookmarkSearchStale =
        "EBookBookmarkSearchStale";
    public const string EBookBookmarkSearchTargetUnavailable =
        "EBookBookmarkSearchTargetUnavailable";
    public const string EBookBookmarkSearchOpened =
        "EBookBookmarkSearchOpened";
    public const string EBookBookmarkSearchOpenedBookOnly =
        "EBookBookmarkSearchOpenedBookOnly";
    public const string EBookBookmarkSearchOpen =
        "EBookBookmarkSearchOpen";
    public const string EBookBookmarkSearchOpenAutomationNameFormat =
        "EBookBookmarkSearchOpenAutomationNameFormat";
    public const string EBookBookmarkSearchHitAccessibleFormat =
        "EBookBookmarkSearchHitAccessibleFormat";
    public const string EBookBookmarkSearchBookTitleMatch =
        "EBookBookmarkSearchBookTitleMatch";
    public const string EBookBookmarkSearchLabelMatch =
        "EBookBookmarkSearchLabelMatch";
    public const string EBookBookmarkSearchBothMatch =
        "EBookBookmarkSearchBothMatch";
    public const string EBookBookmarkSearchPdfPositionFormat =
        "EBookBookmarkSearchPdfPositionFormat";
    public const string EBookBookmarkSearchEpubPositionFormat =
        "EBookBookmarkSearchEpubPositionFormat";
    public const string EBookBookmarkSearchPreview =
        "EBookBookmarkSearchPreview";
    public const string EBookBookmarkSearchHidePreview =
        "EBookBookmarkSearchHidePreview";
    public const string EBookBookmarkSearchPreviewLoading =
        "EBookBookmarkSearchPreviewLoading";
    public const string EBookBookmarkSearchPreviewUnavailable =
        "EBookBookmarkSearchPreviewUnavailable";
    public const string EBookBookmarkSearchPreviewAccessibleFormat =
        "EBookBookmarkSearchPreviewAccessibleFormat";
    public const string EBookBookmarkSearchHidePreviewAccessibleFormat =
        "EBookBookmarkSearchHidePreviewAccessibleFormat";
    public const string EBookBookmarkSearchPreviewTextAccessibleFormat =
        "EBookBookmarkSearchPreviewTextAccessibleFormat";
    public const string EBookBookmarkSearchBatchSelectionUnsupported =
        "EBookBookmarkSearchBatchSelectionUnsupported";
    public const string EBookReaderProgressSaving = "EBookReaderProgressSaving";
    public const string EBookReaderProgressSaved =
        "EBookReaderProgressSaved";
    public const string EBookReaderProgressSaveFailed =
        "EBookReaderProgressSaveFailed";
    public const string EBookReaderProgressRestoreFailed =
        "EBookReaderProgressRestoreFailed";
    public const string EBookReaderProgressRestoreInvalid =
        "EBookReaderProgressRestoreInvalid";
    public const string EBookReaderSaveReadingSettings =
        "EBookReaderSaveReadingSettings";
    public const string EBookReaderReadingSettingsSaved =
        "EBookReaderReadingSettingsSaved";
    public const string EBookReaderReadingSettingsSessionOnly =
        "EBookReaderReadingSettingsSessionOnly";
    public const string EBookReaderReadingSettingsSaveFailedFormat =
        "EBookReaderReadingSettingsSaveFailedFormat";
    public const string ComicReaderPreviousPage =
        "ComicReaderPreviousPage";
    public const string ComicReaderProgressSaved =
        "ComicReaderProgressSaved";
    public const string ComicReaderPageWaitingForDisplay =
        "ComicReaderPageWaitingForDisplay";
    public const string ComicReaderReadingCanvasAccessibleName =
        "ComicReaderReadingCanvasAccessibleName";
    public const string ComicReaderReadingDirection =
        "ComicReaderReadingDirection";
    public const string ComicReaderReadingDirectionLeftToRightLabel =
        "ComicReaderReadingDirectionLeftToRightLabel";
    public const string ComicReaderReadingDirectionRightToLeftLabel =
        "ComicReaderReadingDirectionRightToLeftLabel";
    public const string ComicReaderReadingPageLayout =
        "ComicReaderReadingPageLayout";
    public const string ComicReaderReadingPageLayoutSingleLabel =
        "ComicReaderReadingPageLayoutSingleLabel";
    public const string ComicReaderReadingPageLayoutDoubleLabel =
        "ComicReaderReadingPageLayoutDoubleLabel";
    public const string ComicReaderReadingPageLayoutContinuousLabel =
        "ComicReaderReadingPageLayoutContinuousLabel";
    public const string ComicReaderReadingPageInvalid =
        "ComicReaderReadingPageInvalid";
    public const string ComicReaderReadingPageRangeFormat =
        "ComicReaderReadingPageRangeFormat";
    public const string ComicReaderReadingPageUnavailable =
        "ComicReaderReadingPageUnavailable";
    public const string ComicReaderPagePresentedForSave =
        "ComicReaderPagePresentedForSave";
    public const string ComicReaderReadingPositionNotSaved =
        "ComicReaderReadingPositionNotSaved";
    public const string ComicReaderReadingPositionAlreadyCurrent =
        "ComicReaderReadingPositionAlreadyCurrent";
    public const string ComicReaderReady = "ComicReaderReady";
    public const string ComicReaderReconciliationApplied =
        "ComicReaderReconciliationApplied";
    public const string ComicReaderReconciliationHeading =
        "ComicReaderReconciliationHeading";
    public const string ComicReaderReconciliationRejected =
        "ComicReaderReconciliationRejected";
    public const string ComicReaderReconciliationSummaryFormat =
        "ComicReaderReconciliationSummaryFormat";
    public const string ComicReaderRedo = "ComicReaderRedo";
    public const string ComicReaderRedoApplied = "ComicReaderRedoApplied";
    public const string ComicReaderRejectReconciliation =
        "ComicReaderRejectReconciliation";
    public const string ComicReaderResetNatural =
        "ComicReaderResetNatural";
    public const string ComicReaderResetSource = "ComicReaderResetSource";
    public const string ComicReaderReverseSelection =
        "ComicReaderReverseSelection";
    public const string ComicReaderSaveBookmark =
        "ComicReaderSaveBookmark";
    public const string ComicReaderServiceUnavailable =
        "ComicReaderServiceUnavailable";
    public const string ComicReaderSessionCleanupFailed =
        "ComicReaderSessionCleanupFailed";
    public const string ComicReaderSelectionSummaryFormat =
        "ComicReaderSelectionSummaryFormat";
    public const string ComicReaderSortNameAscending =
        "ComicReaderSortNameAscending";
    public const string ComicReaderSortNameDescending =
        "ComicReaderSortNameDescending";
    public const string ComicReaderSortTime = "ComicReaderSortTime";
    public const string ComicReaderSortTimeAscending =
        "ComicReaderSortTimeAscending";
    public const string ComicReaderSortTimeDescending =
        "ComicReaderSortTimeDescending";
    public const string ComicReaderSourceKindChanged =
        "ComicReaderSourceKindChanged";
    public const string ComicReaderSourceOrderRestored =
        "ComicReaderSourceOrderRestored";
    public const string ComicReaderTransferBookmarks =
        "ComicReaderTransferBookmarks";
    public const string ComicReaderTransferProgress =
        "ComicReaderTransferProgress";
    public const string ComicReaderThumbnailUnavailable =
        "ComicReaderThumbnailUnavailable";
    public const string ComicReaderTimeSortUnavailable =
        "ComicReaderTimeSortUnavailable";
    public const string ComicReaderTimeSortAvailable =
        "ComicReaderTimeSortAvailable";
    public const string ComicReaderTimeSortUnknownWarning =
        "ComicReaderTimeSortUnknownWarning";
    public const string ComicReaderTimeSortIncomparableWarning =
        "ComicReaderTimeSortIncomparableWarning";
    public const string ComicReaderTimeSortZoneWarning =
        "ComicReaderTimeSortZoneWarning";
    public const string ComicReaderUnavailable = "ComicReaderUnavailable";
    public const string ComicReaderUndo = "ComicReaderUndo";
    public const string ComicReaderUndoApplied = "ComicReaderUndoApplied";
    public const string ComicReaderUseNaturalOrder =
        "ComicReaderUseNaturalOrder";
    public const string ComicReaderUseSourceOrder =
        "ComicReaderUseSourceOrder";
    public const string ComicReaderWriteFailedFormat =
        "ComicReaderWriteFailedFormat";
    public const string ComicReaderZoom = "ComicReaderZoom";
    public const string TaxonomyKindAuthor = "TaxonomyKindAuthor";
    public const string TaxonomyKindSeries = "TaxonomyKindSeries";
    public const string TaxonomyKindTag = "TaxonomyKindTag";
    public const string TaxonomyNameRequired = "TaxonomyNameRequired";
    public const string TaxonomyCreated = "TaxonomyCreated";
    public const string TaxonomyInvalidName = "TaxonomyInvalidName";
    public const string TaxonomySelectFirst = "TaxonomySelectFirst";
    public const string TaxonomyNameConflictRefresh =
        "TaxonomyNameConflictRefresh";
    public const string TaxonomyNameConflictCanMerge =
        "TaxonomyNameConflictCanMerge";
    public const string TaxonomyNotFound = "TaxonomyNotFound";
    public const string TaxonomyRenameFailed = "TaxonomyRenameFailed";
    public const string TaxonomyRenamed = "TaxonomyRenamed";
    public const string TaxonomySelectToMerge = "TaxonomySelectToMerge";
    public const string TaxonomyMerged = "TaxonomyMerged";
    public const string TaxonomySelectToDelete = "TaxonomySelectToDelete";
    public const string TaxonomyDeleted = "TaxonomyDeleted";
    public const string TaxonomyUndoCompleted = "TaxonomyUndoCompleted";
    public const string TaxonomyOperationFailed = "TaxonomyOperationFailed";
    public const string TaxonomyQueryChangedSelectionCleared =
        "TaxonomyQueryChangedSelectionCleared";
    public const string TaxonomyLoadFailed = "TaxonomyLoadFailed";
    public const string TaxonomyUndoBannerFormat =
        "TaxonomyUndoBannerFormat";
    public const string TaxonomyDeleteBlockedFormat =
        "TaxonomyDeleteBlockedFormat";
    public const string TaxonomyErrorSelectionInvalid =
        "TaxonomyErrorSelectionInvalid";
    public const string TaxonomyErrorNotFound = "TaxonomyErrorNotFound";
    public const string TaxonomyErrorKindMismatch =
        "TaxonomyErrorKindMismatch";
    public const string TaxonomyErrorTargetInvalid =
        "TaxonomyErrorTargetInvalid";
    public const string TaxonomyErrorNameInvalid =
        "TaxonomyErrorNameInvalid";
    public const string TaxonomyErrorNameConflict =
        "TaxonomyErrorNameConflict";
    public const string TaxonomyErrorPreviewStale =
        "TaxonomyErrorPreviewStale";
    public const string TaxonomyErrorDeleteInUse =
        "TaxonomyErrorDeleteInUse";
    public const string TaxonomyErrorUndoUnavailable =
        "TaxonomyErrorUndoUnavailable";
    public const string TaxonomyErrorUndoConflict =
        "TaxonomyErrorUndoConflict";
    public const string TaxonomyMaintenanceFailedFormat =
        "TaxonomyMaintenanceFailedFormat";
    public const string TaxonomyOperationMerge = "TaxonomyOperationMerge";
    public const string TaxonomyOperationDelete = "TaxonomyOperationDelete";
    public const string TaxonomyOperationUndo = "TaxonomyOperationUndo";
    public const string TaxonomyCreateTermTitleFormat =
        "TaxonomyCreateTermTitleFormat";
    public const string TaxonomyRenameTermTitle = "TaxonomyRenameTermTitle";
    public const string TaxonomyTermNamePlaceholder =
        "TaxonomyTermNamePlaceholder";
    public const string TaxonomyTermNameInputName =
        "TaxonomyTermNameInputName";
    public const string TaxonomyNameDialogName = "TaxonomyNameDialogName";
    public const string CommonConfirm = "CommonConfirm";
    public const string CommonCancel = "CommonCancelLabel";
    public const string CommonListSeparator = "CommonListSeparator";
    public const string ConflictRegistrationIncoming =
        "ConflictRegistrationIncoming";
    public const string ConflictRegistrationRegistered =
        "ConflictRegistrationRegistered";
    public const string ConflictRegistrationUnregistered =
        "ConflictRegistrationUnregistered";
    public const string ConflictReasonNew = "ConflictReasonNew";
    public const string ConflictReasonName = "ConflictReasonName";
    public const string ConflictReasonContent = "ConflictReasonContent";
    public const string ConflictReasonConfirm = "ConflictReasonConfirm";
    public const string ConflictValueUnset = "ConflictValueUnset";
    public const string BatchMetadataInvalidOperation =
        "BatchMetadataInvalidOperation";
    public const string BatchMetadataInputInvalid =
        "BatchMetadataInputInvalid";
    public const string BatchMetadataAddSelectionRequired =
        "BatchMetadataAddSelectionRequired";
    public const string BatchMetadataRemoveSelectionRequired =
        "BatchMetadataRemoveSelectionRequired";
    public const string BatchMetadataReplaceFieldRequired =
        "BatchMetadataReplaceFieldRequired";
    public const string BatchMetadataReplaceValueOrClear =
        "BatchMetadataReplaceValueOrClear";
    public const string BatchMetadataVersionConflict =
        "BatchMetadataVersionConflict";
    public const string BatchMetadataSelectionChanged =
        "BatchMetadataSelectionChanged";
    public const string BatchMetadataIncomplete = "BatchMetadataIncomplete";
    public const string BatchMetadataUpdatedFormat =
        "BatchMetadataUpdatedFormat";
    public const string NamingRulePrefix = "NamingRulePrefix";
    public const string NamingRuleSuffix = "NamingRuleSuffix";
    public const string NamingRuleReplace = "NamingRuleReplace";
    public const string NamingRuleRemoveText = "NamingRuleRemoveText";
    public const string NamingRuleRemoveBrackets = "NamingRuleRemoveBrackets";
    public const string NamingRuleCase = "NamingRuleCase";
    public const string NamingRuleSequence = "NamingRuleSequence";
    public const string NamingRuleMetadataTemplate =
        "NamingRuleMetadataTemplate";
    public const string NamingRuleUnknown = "NamingRuleUnknown";
    public const string NamingRuleSequenceSummaryFormat =
        "NamingRuleSequenceSummaryFormat";
    public const string NamingErrorEmpty = "NamingErrorEmpty";
    public const string NamingErrorTooLong = "NamingErrorTooLong";
    public const string NamingErrorPlaceholderMissing =
        "NamingErrorPlaceholderMissing";
    public const string NamingErrorSequenceInvalid =
        "NamingErrorSequenceInvalid";
    public const string NamingErrorReplaceSearchEmpty =
        "NamingErrorReplaceSearchEmpty";
    public const string NamingErrorRemoveTextEmpty =
        "NamingErrorRemoveTextEmpty";
    public const string NamingErrorPlaceholderUnknown =
        "NamingErrorPlaceholderUnknown";
    public const string LibraryBatchDialogPreviewInvalid =
        "LibraryBatchDialogPreviewInvalid";
    public const string LibraryBatchDialogPersistenceFailed =
        "LibraryBatchDialogPersistenceFailed";
    public const string LibraryBatchDialogNoChanges =
        "LibraryBatchDialogNoChanges";
    public const string LibraryBatchDialogIncomplete =
        "LibraryBatchDialogIncomplete";
    public const string LibraryBatchDialogCannotApply =
        "LibraryBatchDialogCannotApply";
    public const string LibraryBatchDialogUpdatedFormat =
        "LibraryBatchDialogUpdatedFormat";
    public const string LibraryBatchDialogCancelled =
        "LibraryBatchDialogCancelled";
    public const string TaxonomyMergePreselectedMissing =
        "TaxonomyMergePreselectedMissing";
    public const string TaxonomyMergeSelectTarget =
        "TaxonomyMergeSelectTarget";
    public const string TaxonomyMergeSameKindRequired =
        "TaxonomyMergeSameKindRequired";
    public const string TaxonomyMergeSourceRequired =
        "TaxonomyMergeSourceRequired";
    public const string TaxonomyMergeCompletedFormat =
        "TaxonomyMergeCompletedFormat";
    public const string TaxonomyMergeCancelled = "TaxonomyMergeCancelled";
    public const string TaxonomyMergeErrorSelectionInvalid =
        "TaxonomyMergeErrorSelectionInvalid";
    public const string TaxonomyMergeErrorNotFound =
        "TaxonomyMergeErrorNotFound";
    public const string TaxonomyMergeErrorKindMismatch =
        "TaxonomyMergeErrorKindMismatch";
    public const string TaxonomyMergeErrorTargetInvalid =
        "TaxonomyMergeErrorTargetInvalid";
    public const string TaxonomyMergeErrorNameInvalid =
        "TaxonomyMergeErrorNameInvalid";
    public const string TaxonomyMergeErrorNameConflict =
        "TaxonomyMergeErrorNameConflict";
    public const string TaxonomyMergeErrorPreviewStale =
        "TaxonomyMergeErrorPreviewStale";
    public const string TaxonomyMergeErrorIncomplete =
        "TaxonomyMergeErrorIncomplete";
    public const string TaxonomyMergeLocationInbox =
        "TaxonomyMergeLocationInbox";
    public const string TaxonomyMergeLocationLibrary =
        "TaxonomyMergeLocationLibrary";
    public const string TaxonomyMergeNoRelevantTerms =
        "TaxonomyMergeNoRelevantTerms";
    public const string LibraryMissingRemoveWarning =
        "LibraryMissingRemoveWarning";
    public const string LibraryMissingRemoveWarningName =
        "LibraryMissingRemoveWarningName";
    public const string LibraryMissingRemoveTitle =
        "LibraryMissingRemoveTitle";
    public const string LibraryMissingRemovePrimary =
        "LibraryMissingRemovePrimary";
    public const string LibraryMissingRemoveDialogName =
        "LibraryMissingRemoveDialogName";
    public const string TaxonomyDeleteListAccessibleName =
        "TaxonomyDeleteListAccessibleName";
    public const string TaxonomyDeleteWarning = "TaxonomyDeleteWarning";
    public const string TaxonomyDeleteTitleFormat =
        "TaxonomyDeleteTitleFormat";
    public const string TaxonomyDeletePrimary = "TaxonomyDeletePrimary";
    public const string TaxonomyDeleteDialogName =
        "TaxonomyDeleteDialogName";
    public const string AudioPlay = "AudioPlay";
    public const string AudioPause = "AudioPause";
    public const string AudioPrevious = "AudioPrevious";
    public const string AudioNext = "AudioNext";
    public const string AudioPlaySelected = "AudioPlaySelected";
    public const string AudioPlayAlbum = "AudioPlayAlbum";
    public const string AudioLibraryPlaySuperseded = "AudioLibraryPlaySuperseded";
    public const string AudioPlayAlbumUnavailable =
        "AudioPlayAlbumUnavailable";
    public const string AudioAppendAlbum = "AudioAppendAlbum";
    public const string AudioAppendAlbumAddedFormat =
        "AudioAppendAlbumAddedFormat";
    public const string AudioAppendAlbumAlreadyQueued =
        "AudioAppendAlbumAlreadyQueued";
    public const string AudioAppendAlbumUnavailable =
        "AudioAppendAlbumUnavailable";
    public const string AudioAppendAlbumQueueFull =
        "AudioAppendAlbumQueueFull";
    public const string AudioAppendSelected = "AudioAppendSelected";
    public const string AudioAppendAddedFormat =
        "AudioAppendAddedFormat";
    public const string AudioAppendAlreadyQueued =
        "AudioAppendAlreadyQueued";
    public const string AudioBatchAppendAddedFormat =
        "AudioBatchAppendAddedFormat";
    public const string AudioBatchAppendAddedToEmptyFormat =
        "AudioBatchAppendAddedToEmptyFormat";
    public const string AudioBatchAppendAlreadyQueuedFormat =
        "AudioBatchAppendAlreadyQueuedFormat";
    public const string AudioBatchAppendQueueFull =
        "AudioBatchAppendQueueFull";
    public const string AudioBatchAppendUnavailable =
        "AudioBatchAppendUnavailable";
    public const string AudioBatchPlayNextPlacedFormat =
        "AudioBatchPlayNextPlacedFormat";
    public const string AudioBatchPlayNextAlreadyPlaced =
        "AudioBatchPlayNextAlreadyPlaced";
    public const string AudioBatchPlayNextQueueFull =
        "AudioBatchPlayNextQueueFull";
    public const string AudioBatchPlayNextAmbiguous =
        "AudioBatchPlayNextAmbiguous";
    public const string AudioBatchPlayNextConflict =
        "AudioBatchPlayNextConflict";
    public const string AudioBatchPlayNextUnavailable =
        "AudioBatchPlayNextUnavailable";
    public const string AudioBatchPlayNextFailed =
        "AudioBatchPlayNextFailed";
    public const string AudioPlayNextSelected =
        "AudioPlayNextSelected";
    public const string AudioInsertedNextFormat =
        "AudioInsertedNextFormat";
    public const string AudioMovedNextFormat =
        "AudioMovedNextFormat";
    public const string AudioInsertNextNoChange =
        "AudioInsertNextNoChange";
    public const string AudioQueueEditSuperseded = "AudioQueueEditSuperseded";
    public const string AudioInsertNextUnavailable =
        "AudioInsertNextUnavailable";
    public const string AudioInsertNextAmbiguous =
        "AudioInsertNextAmbiguous";
    public const string AudioQueueFull = "AudioQueueFull";
    public const string AudioQueueHeading = "AudioQueueHeading";
    public const string AudioQueueHeadingCountFormat =
        "AudioQueueHeadingCountFormat";
    public const string AudioQueueHeadingPositionFormat =
        "AudioQueueHeadingPositionFormat";
    public const string AudioQueueItemDurationAccessibleFormat =
        "AudioQueueItemDurationAccessibleFormat";
    public const string AudioQueueItemDurationUnknownAccessible =
        "AudioQueueItemDurationUnknownAccessible";
    public const string AudioQueueKnownDurationFormat =
        "AudioQueueKnownDurationFormat";
    public const string AudioQueueKnownDurationPartialFormat =
        "AudioQueueKnownDurationPartialFormat";
    public const string AudioQueueDurationAllUnknownFormat =
        "AudioQueueDurationAllUnknownFormat";
    public const string AudioQueueEmpty = "AudioQueueEmpty";
    public const string AudioClearQueueNotSaved =
        "AudioClearQueueNotSaved";
    public const string AudioClearQueueConflict =
        "AudioClearQueueConflict";
    public const string AudioUndoClearQueue = "AudioUndoClearQueue";
    public const string AudioClearQueueUndone = "AudioClearQueueUndone";
    public const string AudioClearQueueUndoUnavailable =
        "AudioClearQueueUndoUnavailable";
    public const string AudioUndoRemoveQueueEntry =
        "AudioUndoRemoveQueueEntry";
    public const string AudioQueueEntryRemovedFormat =
        "AudioQueueEntryRemovedFormat";
    public const string AudioQueueEntryRemovalUnavailable =
        "AudioQueueEntryRemovalUnavailable";
    public const string AudioQueueEntryRemovalUndoneFormat =
        "AudioQueueEntryRemovalUndoneFormat";
    public const string AudioQueueEntryRemovalUndoUnavailable =
        "AudioQueueEntryRemovalUndoUnavailable";
    public const string AudioLocateCurrentQueueItem =
        "AudioLocateCurrentQueueItem";
    public const string AudioCurrentQueueItemLocated =
        "AudioCurrentQueueItemLocated";
    public const string AudioQueueLocateLabel = "AudioQueueLocateLabel";
    public const string AudioQueueLocatePlaceholder =
        "AudioQueueLocatePlaceholder";
    public const string AudioQueueLocateAction = "AudioQueueLocateAction";
    public const string AudioQueueLocatePrompt = "AudioQueueLocatePrompt";
    public const string AudioQueueSongTitleFormat =
        "AudioQueueSongTitleFormat";
    public const string AudioQueueLocateDescriptionFormat =
        "AudioQueueLocateDescriptionFormat";
    public const string AudioQueueLocateMetadataPending =
        "AudioQueueLocateMetadataPending";
    public const string AudioQueueLocateMetadataUnavailable =
        "AudioQueueLocateMetadataUnavailable";
    public const string AudioQueueLocatePartialLoadingFormat =
        "AudioQueueLocatePartialLoadingFormat";
    public const string AudioQueueLocatePartialUnavailableFormat =
        "AudioQueueLocatePartialUnavailableFormat";
    public const string AudioQueueLocateEmpty = "AudioQueueLocateEmpty";
    public const string AudioQueueLocateFoundFormat =
        "AudioQueueLocateFoundFormat";
    public const string AudioQueueLocateLimitedFormat =
        "AudioQueueLocateLimitedFormat";
    public const string AudioQueueLocateRangeFormat =
        "AudioQueueLocateRangeFormat";
    public const string AudioQueueLocateShowMore =
        "AudioQueueLocateShowMore";
    public const string AudioQueueLocateFocusingFormat =
        "AudioQueueLocateFocusingFormat";
    public const string AudioQueueLocateFocusFailed =
        "AudioQueueLocateFocusFailed";
    public const string AudioQueueLocateLocatedFormat =
        "AudioQueueLocateLocatedFormat";
    public const string AudioQueuePositionFormat =
        "AudioQueuePositionFormat";
    public const string AudioQueueEntryIdFormat =
        "AudioQueueEntryIdFormat";
    public const string AudioQueueLocateResultAccessibleFormat =
        "AudioQueueLocateResultAccessibleFormat";
    public const string AudioQueueLocateResultWithSongTitleAccessibleFormat =
        "AudioQueueLocateResultWithSongTitleAccessibleFormat";
    public const string AudioQueueLocateSwitchToTrackAccessibleFormat =
        "AudioQueueLocateSwitchToTrackAccessibleFormat";
    public const string AudioShowCurrentTrackInLibrary =
        "AudioShowCurrentTrackInLibrary";
    public const string AudioShowCurrentTrackInLibraryAccessibleName =
        "AudioShowCurrentTrackInLibraryAccessibleName";
    public const string AudioOpeningCurrentTrackInLibrary =
        "AudioOpeningCurrentTrackInLibrary";
    public const string AudioCurrentTrackShownInLibrary =
        "AudioCurrentTrackShownInLibrary";
    public const string AudioCurrentTrackLibraryUnavailable =
        "AudioCurrentTrackLibraryUnavailable";
    public const string AudioCurrentTrackLibraryShuttingDown =
        "AudioCurrentTrackLibraryShuttingDown";
    public const string AudioCurrentTrackLibraryFailed =
        "AudioCurrentTrackLibraryFailed";
    public const string AudioShowQueueEntryInLibrary =
        "AudioShowQueueEntryInLibrary";
    public const string AudioShowQueueEntryInLibraryFormat =
        "AudioShowQueueEntryInLibraryFormat";
    public const string AudioOpeningQueueEntryInLibrary =
        "AudioOpeningQueueEntryInLibrary";
    public const string AudioQueueEntryShownInLibrary =
        "AudioQueueEntryShownInLibrary";
    public const string AudioQueueEntryLibraryUnavailable =
        "AudioQueueEntryLibraryUnavailable";
    public const string AudioQueueEntryLibraryShuttingDown =
        "AudioQueueEntryLibraryShuttingDown";
    public const string AudioQueueEntryLibraryFailed =
        "AudioQueueEntryLibraryFailed";
    public const string AudioQueueEntryLibrarySuperseded =
        "AudioQueueEntryLibrarySuperseded";
    public const string AudioVolumeFormat = "AudioVolumeFormat";
    public const string AudioVolumeMutedFormat =
        "AudioVolumeMutedFormat";
    public const string AudioMute = "AudioMute";
    public const string AudioUnmute = "AudioUnmute";
    public const string AudioVolumeChangeFailed =
        "AudioVolumeChangeFailed";
    public const string AudioPlaybackRateAccessibleFormat =
        "AudioPlaybackRateAccessibleFormat";
    public const string AudioPlaybackRateMenuTitle =
        "AudioPlaybackRateMenuTitle";
    public const string AudioPlaybackRateHelpFormat =
        "AudioPlaybackRateHelpFormat";
    public const string AudioPlaybackRateUnavailable =
        "AudioPlaybackRateUnavailable";
    public const string AudioPlaybackRateUnsupported =
        "AudioPlaybackRateUnsupported";
    public const string AudioPlaybackRateUnprepared =
        "AudioPlaybackRateUnprepared";
    public const string AudioPlaybackRateChangeFailed =
        "AudioPlaybackRateChangeFailed";
    public const string AudioQueueLimitedFormat = "AudioQueueLimitedFormat";
    public const string AudioMoveUp = "AudioMoveUp";
    public const string AudioMoveDown = "AudioMoveDown";
    public const string AudioQueueMovedToPositionFormat = "AudioQueueMovedToPositionFormat";
    public const string AudioQueueMovedToStartFormat =
        "AudioQueueMovedToStartFormat";
    public const string AudioQueueMovedToEndFormat =
        "AudioQueueMovedToEndFormat";
    public const string AudioQueueAlreadyAtStart =
        "AudioQueueAlreadyAtStart";
    public const string AudioQueueAlreadyAtEnd =
        "AudioQueueAlreadyAtEnd";
    public const string AudioQueueMoveUnavailable =
        "AudioQueueMoveUnavailable";
    public const string AudioQueueMoveShuffleNotice =
        "AudioQueueMoveShuffleNotice";
    public const string AudioRemove = "AudioRemove";
    public const string AudioMoveUpFormat = "AudioMoveUpFormat";
    public const string AudioMoveDownFormat = "AudioMoveDownFormat";
    public const string AudioMoveToStartFormat =
        "AudioMoveToStartFormat";
    public const string AudioMoveToEndFormat =
        "AudioMoveToEndFormat";
    public const string AudioRemoveFormat = "AudioRemoveFormat";
    public const string AudioUnknownTrack = "AudioUnknownTrack";
    public const string AudioUnknownArtistAlbum = "AudioUnknownArtistAlbum";
    public const string AudioMetadataUnknown = "AudioMetadataUnknown";
    public const string AudioStateUnknown = "AudioStateUnknown";
    public const string AudioStateStopped = "AudioStateStopped";
    public const string AudioStatePaused = "AudioStatePaused";
    public const string AudioStateBuffering = "AudioStateBuffering";
    public const string AudioStatePlaying = "AudioStatePlaying";
    public const string AudioStateEnded = "AudioStateEnded";
    public const string AudioStateClosed = "AudioStateClosed";
    public const string AudioCodecUnavailable = "AudioCodecUnavailable";
    public const string AudioUnsupported = "AudioUnsupported";
    public const string AudioSourceUnavailable = "AudioSourceUnavailable";
    public const string AudioSourceChanged = "AudioSourceChanged";
    public const string AudioRestoreUnmapped = "AudioRestoreUnmapped";
    public const string AudioReleaseUnknown = "AudioReleaseUnknown";
    public const string AudioPlaybackFailed = "AudioPlaybackFailed";
    public const string AudioSeekUnavailable = "AudioSeekUnavailable";
    public const string AudioSeekBackward10Button = "AudioSeekBackward10Button";
    public const string AudioSeekForward10Button = "AudioSeekForward10Button";
    public const string AudioSeekBackward10Label = "AudioSeekBackward10Label";
    public const string AudioSeekForward10Label = "AudioSeekForward10Label";
    public const string AudioSeekRelativeUnavailable =
        "AudioSeekRelativeUnavailable";
    public const string AudioSeekRelativeStateUnavailable =
        "AudioSeekRelativeStateUnavailable";
    public const string AudioSeekRelativePositionUnavailable =
        "AudioSeekRelativePositionUnavailable";
    public const string AudioSeekRelativeScrubActiveHelp =
        "AudioSeekRelativeScrubActiveHelp";
    public const string AudioSeekBackward10Help =
        "AudioSeekBackward10Help";
    public const string AudioSeekForward10Help =
        "AudioSeekForward10Help";
    public const string AudioSeekBackward10AtStartHelp =
        "AudioSeekBackward10AtStartHelp";
    public const string AudioSeekForward10NearEndHelp =
        "AudioSeekForward10NearEndHelp";
    public const string AudioMiniPlayerDurationModeName =
        "AudioMiniPlayerDurationModeName";
    public const string AudioMiniPlayerDurationModeTotalFormat =
        "AudioMiniPlayerDurationModeTotalFormat";
    public const string AudioMiniPlayerDurationModeRemainingFormat =
        "AudioMiniPlayerDurationModeRemainingFormat";
    public const string AudioMiniPlayerRemainingFormat =
        "AudioMiniPlayerRemainingFormat";
    public const string AudioPersistenceUnavailable =
        "AudioPersistenceUnavailable";
    public const string AudioPersistenceConflict = "AudioPersistenceConflict";
    public const string AudioPersistenceFailed = "AudioPersistenceFailed";
    public const string AudioProviderUnavailable =
        "AudioProviderUnavailable";
    public const string AudioSystemControlsUnavailable =
        "AudioSystemControlsUnavailable";
    public const string AudioOperationCancelled = "AudioOperationCancelled";
    public const string AudioOperationFailed = "AudioOperationFailed";
    public const string AudioRepeatFormat = "AudioRepeatFormat";
    public const string AudioRepeatOff = "AudioRepeatOff";
    public const string AudioRepeatOne = "AudioRepeatOne";
    public const string AudioRepeatAll = "AudioRepeatAll";
    public const string AudioShuffleOn = "AudioShuffleOn";
    public const string AudioShuffleOff = "AudioShuffleOff";
    public const string LibraryMediaKindAudio = "LibraryMediaKindAudio";
    public const string LibraryMediaKindSoftware =
        "LibraryMediaKindSoftware";
    public const string SearchPrompt = "SearchPrompt";
    public const string SearchCompletedFormat = "SearchCompletedFormat";
    public const string SearchSubmittedScopeNames =
        "SearchSubmittedScopeNames";
    public const string SearchSubmittedScopeMusicTags =
        "SearchSubmittedScopeMusicTags";
    public const string SearchResultMusicTitleFormat =
        "SearchResultMusicTitleFormat";
    public const string SearchScopedUnsupported =
        "SearchScopedUnsupported";
    public const string SearchPartiallyFailed = "SearchPartiallyFailed";
    public const string SearchFailed = "SearchFailed";
    public const string SearchTextTooLong = "SearchTextTooLong";
    public const string SearchTextInvalid = "SearchTextInvalid";
    public const string SearchGroupLibraryTitle = "SearchGroupLibraryTitle";
    public const string SearchGroupLibraryDescription =
        "SearchGroupLibraryDescription";
    public const string SearchGroupInboxTitle = "SearchGroupInboxTitle";
    public const string SearchGroupInboxDescription =
        "SearchGroupInboxDescription";
    public const string SearchGroupAuthorsTitle = "SearchGroupAuthorsTitle";
    public const string SearchGroupAuthorsDescription =
        "SearchGroupAuthorsDescription";
    public const string SearchGroupSeriesTitle = "SearchGroupSeriesTitle";
    public const string SearchGroupSeriesDescription =
        "SearchGroupSeriesDescription";
    public const string SearchGroupTagsTitle = "SearchGroupTagsTitle";
    public const string SearchGroupTagsDescription =
        "SearchGroupTagsDescription";
    public const string SearchGroupUnknownTitle = "SearchGroupUnknownTitle";
    public const string SearchGroupUnknownDescription =
        "SearchGroupUnknownDescription";
    public const string SearchGroupNoMatches = "SearchGroupNoMatches";
    public const string SearchGroupFailedFormat = "SearchGroupFailedFormat";
    public const string SearchGroupHasMore = "SearchGroupHasMore";
    public const string SearchLibraryItemDetailFormat =
        "SearchLibraryItemDetailFormat";
    public const string SearchInboxItemDetailFormat =
        "SearchInboxItemDetailFormat";
    public const string SearchLibraryActualFileFormat =
        "SearchLibraryActualFileFormat";
    public const string SearchLibraryActualNameFormat =
        "SearchLibraryActualNameFormat";
    public const string SearchLibraryActualFolderFormat =
        "SearchLibraryActualFolderFormat";
    public const string SearchLibrarySoftwarePackageFormat =
        "SearchLibrarySoftwarePackageFormat";
    public const string SearchInboxActualNameFormat =
        "SearchInboxActualNameFormat";
    public const string SearchActualNameNotRecorded =
        "SearchActualNameNotRecorded";
    public const string SearchResultActionLibrary =
        "SearchResultActionLibrary";
    public const string SearchResultActionInbox =
        "SearchResultActionInbox";
    public const string SearchResultActionTaxonomy =
        "SearchResultActionTaxonomy";
    public const string SearchResultActionViewLibraryFiles =
        "SearchResultActionViewLibraryFiles";
    public const string SearchResultRelatedFilesAccessibleNameFormat =
        "SearchResultRelatedFilesAccessibleNameFormat";
    public const string SearchTaxonomyItemDetailFormat =
        "SearchTaxonomyItemDetailFormat";
    public const string SearchTaxonomyKindUnknown =
        "SearchTaxonomyKindUnknown";
    public const string SearchNavigationMissing =
        "SearchNavigationMissing";
    public const string SearchNavigationFailed = "SearchNavigationFailed";
    public const string SearchNavigationShuttingDown =
        "SearchNavigationShuttingDown";
    public const string SearchNavigationMetadataFailed =
        "SearchNavigationMetadataFailed";
    public const string SearchHostChanged = "SearchHostChanged";
    public const string SearchUnavailableBeforeReady =
        "SearchUnavailableBeforeReady";
    public const string SearchResultAccessibleNameSeparator =
        "SearchResultAccessibleNameSeparator";
    public const string ActivityHeading = "ActivityHeading";
    public const string ActivityDescription = "ActivityDescription";
    public const string ActivityRefresh = "ActivityRefresh";
    public const string ActivityPrompt = "ActivityPrompt";
    public const string ActivityUnavailableBeforeReady =
        "ActivityUnavailableBeforeReady";
    public const string ActivityUnavailableDuringClosing =
        "ActivityUnavailableDuringClosing";
    public const string ActivityLoading = "ActivityLoading";
    public const string ActivityLoadedFormat = "ActivityLoadedFormat";
    public const string ActivityPartiallyFailed =
        "ActivityPartiallyFailed";
    public const string ActivityFailed = "ActivityFailed";
    public const string ActivitySummaryUnknown =
        "ActivitySummaryUnknown";
    public const string ActivitySummaryCountsFormat =
        "ActivitySummaryCountsFormat";
    public const string ActivityCoverageAll = "ActivityCoverageAll";
    public const string ActivityCoverageMore = "ActivityCoverageMore";
    public const string ActivityCoverageUnknown =
        "ActivityCoverageUnknown";
    public const string ActivityRowsEmpty = "ActivityRowsEmpty";
    public const string ActivityIssueFormat = "ActivityIssueFormat";
    public const string ActivityUnknownValue = "ActivityUnknownValue";
    public const string ActivityTaskFormat = "ActivityTaskFormat";
    public const string ActivityTaskUnknown = "ActivityTaskUnknown";
    public const string ActivityObservationFormat =
        "ActivityObservationFormat";
    public const string ActivityInboxFactsFormat =
        "ActivityInboxFactsFormat";
    public const string ActivityStateFormat = "ActivityStateFormat";
    public const string ActivityProgressFormat =
        "ActivityProgressFormat";
    public const string ActivityProgressUnknown =
        "ActivityProgressUnknown";
    public const string ActivityOpenInbox = "ActivityOpenInbox";
    public const string ActivityRowAccessibleNameFormat =
        "ActivityRowAccessibleNameFormat";
    public const string ActivityKindProcessing =
        "ActivityKindProcessing";
    public const string ActivityKindIngestRecovery =
        "ActivityKindIngestRecovery";
    public const string ActivityKindUnknown = "ActivityKindUnknown";
    public const string ActivityStateQueued = "ActivityStateQueued";
    public const string ActivityStateRunning = "ActivityStateRunning";
    public const string ActivityStateInterrupted =
        "ActivityStateInterrupted";
    public const string ActivityStateFailed = "ActivityStateFailed";
    public const string ActivityStateRecoveryBlocked =
        "ActivityStateRecoveryBlocked";
    public const string ActivityStateCleanupPending =
        "ActivityStateCleanupPending";
    public const string ActivityStateUnknown = "ActivityStateUnknown";
    public const string ActivityStateSucceeded = "ActivityStateSucceeded";
    public const string ActivityStateCancelled = "ActivityStateCancelled";
    public const string ActivitySoftwareImportsHeading =
        "ActivitySoftwareImportsHeading";
    public const string ActivitySoftwareImportsDescription =
        "ActivitySoftwareImportsDescription";
    public const string ActivitySoftwareImportsRefresh =
        "ActivitySoftwareImportsRefresh";
    public const string ActivitySoftwareImportsLoadMore =
        "ActivitySoftwareImportsLoadMore";
    public const string ActivitySoftwareImportsPrompt =
        "ActivitySoftwareImportsPrompt";
    public const string ActivitySoftwareImportsLoading =
        "ActivitySoftwareImportsLoading";
    public const string ActivitySoftwareImportsLoadingOlder =
        "ActivitySoftwareImportsLoadingOlder";
    public const string ActivitySoftwareImportsLoadedFormat =
        "ActivitySoftwareImportsLoadedFormat";
    public const string ActivitySoftwareImportsFailed =
        "ActivitySoftwareImportsFailed";
    public const string ActivitySoftwareImportsLoadOlderFailed =
        "ActivitySoftwareImportsLoadOlderFailed";
    public const string ActivitySoftwareImportsUnavailable =
        "ActivitySoftwareImportsUnavailable";
    public const string ActivitySoftwareImportsUnavailableBeforeReady =
        "ActivitySoftwareImportsUnavailableBeforeReady";
    public const string ActivitySoftwareImportsUnavailableDuringClosing =
        "ActivitySoftwareImportsUnavailableDuringClosing";
    public const string ActivitySoftwareImportsRowsEmpty =
        "ActivitySoftwareImportsRowsEmpty";
    public const string ActivitySoftwareImportsCoverageMore =
        "ActivitySoftwareImportsCoverageMore";
    public const string ActivitySoftwareImportsCoverageEnd =
        "ActivitySoftwareImportsCoverageEnd";
    public const string ActivitySoftwareImportsOperationFormat =
        "ActivitySoftwareImportsOperationFormat";
    public const string ActivitySoftwareImportsOperationUnknownFormat =
        "ActivitySoftwareImportsOperationUnknownFormat";
    public const string ActivitySoftwareImportsCreatedFormat =
        "ActivitySoftwareImportsCreatedFormat";
    public const string ActivitySoftwareImportsCommittedFormat =
        "ActivitySoftwareImportsCommittedFormat";
    public const string ActivitySoftwareImportsTimeUnknown =
        "ActivitySoftwareImportsTimeUnknown";
    public const string ActivitySoftwareImportsNameFormat =
        "ActivitySoftwareImportsNameFormat";
    public const string ActivitySoftwareImportsNameUnknown =
        "ActivitySoftwareImportsNameUnknown";
    public const string ActivitySoftwareImportsStateCommittedConfirmed =
        "ActivitySoftwareImportsStateCommittedConfirmed";
    public const string ActivitySoftwareImportsStateNonTerminal =
        "ActivitySoftwareImportsStateNonTerminal";
    public const string ActivitySoftwareImportsStateBlocked =
        "ActivitySoftwareImportsStateBlocked";
    public const string ActivitySoftwareImportsStateUnconfirmed =
        "ActivitySoftwareImportsStateUnconfirmed";
    public const string ActivitySoftwareImportsCleanupKept =
        "ActivitySoftwareImportsCleanupKept";
    public const string ActivitySoftwareImportsCleanupDeclined =
        "ActivitySoftwareImportsCleanupDeclined";
    public const string ActivitySoftwareImportsCleanupCompleted =
        "ActivitySoftwareImportsCleanupCompleted";
    public const string ActivitySoftwareImportsCleanupFailed =
        "ActivitySoftwareImportsCleanupFailed";
    public const string ActivitySoftwareImportsCleanupUnknown =
        "ActivitySoftwareImportsCleanupUnknown";
    public const string ActivitySoftwareImportsCleanupZipNotApplicable =
        "ActivitySoftwareImportsCleanupZipNotApplicable";
    public const string ActivitySoftwareImportsIssueFormat =
        "ActivitySoftwareImportsIssueFormat";
    public const string ActivitySoftwareImportsRowAccessibleNameFormat =
        "ActivitySoftwareImportsRowAccessibleNameFormat";
    public const string ActivitySoftwareImportsOpenLibrary =
        "ActivitySoftwareImportsOpenLibrary";
    public const string ActivitySoftwareImportsOpenLibraryAccessibleNameFormat =
        "ActivitySoftwareImportsOpenLibraryAccessibleNameFormat";
    public const string ActivitySoftwareImportsNavigationUnavailable =
        "ActivitySoftwareImportsNavigationUnavailable";
    public const string ActivitySoftwareImportsNavigationShuttingDown =
        "ActivitySoftwareImportsNavigationShuttingDown";
    public const string ActivitySoftwareImportsNavigationFailed =
        "ActivitySoftwareImportsNavigationFailed";
    public const string ActivitySoftwareImportsNavigationMetadataFailed =
        "ActivitySoftwareImportsNavigationMetadataFailed";
    public const string ActivitySoftwareImportLookupLabel =
        "ActivitySoftwareImportLookupLabel";
    public const string ActivitySoftwareImportLookupPlaceholder =
        "ActivitySoftwareImportLookupPlaceholder";
    public const string ActivitySoftwareImportLookupAction =
        "ActivitySoftwareImportLookupAction";
    public const string ActivitySoftwareImportLookupPrompt =
        "ActivitySoftwareImportLookupPrompt";
    public const string ActivitySoftwareImportLookupLoading =
        "ActivitySoftwareImportLookupLoading";
    public const string ActivitySoftwareImportLookupInvalid =
        "ActivitySoftwareImportLookupInvalid";
    public const string ActivitySoftwareImportLookupNotFound =
        "ActivitySoftwareImportLookupNotFound";
    public const string ActivitySoftwareImportLookupFound =
        "ActivitySoftwareImportLookupFound";
    public const string ActivitySoftwareImportLookupFailed =
        "ActivitySoftwareImportLookupFailed";
    public const string ActivitySoftwareImportLookupUnavailableBeforeReady =
        "ActivitySoftwareImportLookupUnavailableBeforeReady";
    public const string ActivitySoftwareImportLookupUnavailableDuringClosing =
        "ActivitySoftwareImportLookupUnavailableDuringClosing";
    public const string ActivityHistoryHeading = "ActivityHistoryHeadingText";
    public const string ActivityHistoryDescription =
        "ActivityHistoryDescription";
    public const string ActivityHistoryRefresh = "ActivityHistoryRefresh";
    public const string ActivityHistoryLoadMore = "ActivityHistoryLoadMore";
    public const string ActivityHistoryPrompt = "ActivityHistoryPrompt";
    public const string ActivityHistoryJobLookupLabel =
        "ActivityHistoryJobLookupLabel";
    public const string ActivityHistoryJobLookupPlaceholder =
        "ActivityHistoryJobLookupPlaceholder";
    public const string ActivityHistoryJobLookupAction =
        "ActivityHistoryJobLookupAction";
    public const string ActivityHistoryJobLookupPrompt =
        "ActivityHistoryJobLookupPrompt";
    public const string ActivityHistoryJobLookupLoading =
        "ActivityHistoryJobLookupLoading";
    public const string ActivityHistoryJobLookupInvalid =
        "ActivityHistoryJobLookupInvalid";
    public const string ActivityHistoryJobLookupNotFound =
        "ActivityHistoryJobLookupNotFound";
    public const string ActivityHistoryJobLookupFound =
        "ActivityHistoryJobLookupFound";
    public const string ActivityHistoryJobLookupFailed =
        "ActivityHistoryJobLookupFailed";
    public const string ActivityHistoryLoading = "ActivityHistoryLoading";
    public const string ActivityHistoryLoadingMore =
        "ActivityHistoryLoadingMore";
    public const string ActivityHistoryLoadedFormat =
        "ActivityHistoryLoadedFormat";
    public const string ActivityHistoryFailed = "ActivityHistoryFailed";
    public const string ActivityHistoryUnavailable =
        "ActivityHistoryUnavailable";
    public const string ActivityHistoryUnavailableBeforeReady =
        "ActivityHistoryUnavailableBeforeReady";
    public const string ActivityHistoryUnavailableDuringClosing =
        "ActivityHistoryUnavailableDuringClosing";
    public const string ActivityHistoryRowsEmpty =
        "ActivityHistoryRowsEmpty";
    public const string ActivityHistoryCoverageMore =
        "ActivityHistoryCoverageMore";
    public const string ActivityHistoryCoverageEnd =
        "ActivityHistoryCoverageEnd";
    public const string ActivityHistoryCoveragePartial =
        "ActivityHistoryCoveragePartial";
    public const string ActivityHistoryIssueFormat =
        "ActivityHistoryIssueFormat";
    public const string ActivityHistoryJobFormat =
        "ActivityHistoryJobFormat";
    public const string ActivityHistoryJobUnknownFormat =
        "ActivityHistoryJobUnknownFormat";
    public const string ActivityHistoryInboxFormat =
        "ActivityHistoryInboxFormat";
    public const string ActivityHistoryInboxUnknown =
        "ActivityHistoryInboxUnknown";
    public const string ActivityHistoryOpenInbox =
        "ActivityHistoryOpenInbox";
    public const string ActivityHistoryOpenInboxAccessibleNameFormat =
        "ActivityHistoryOpenInboxAccessibleNameFormat";
    public const string ActivityHistoryOpenOutput =
        "ActivityHistoryOpenOutput";
    public const string ActivityHistoryOpenOutputAccessibleNameFormat =
        "ActivityHistoryOpenOutputAccessibleNameFormat";
    public const string ActivityHistoryRetry =
        "ActivityHistoryRetry";
    public const string ActivityHistoryRetryAccessibleNameFormat =
        "ActivityHistoryRetryAccessibleNameFormat";
    public const string ActivityHistoryViewInboxHistory =
        "ActivityHistoryViewInboxHistory";
    public const string ActivityHistoryViewInboxHistoryAccessibleNameFormat =
        "ActivityHistoryViewInboxHistoryAccessibleNameFormat";
    public const string ActivityHistoryInboxItemHeading =
        "ActivityHistoryInboxItemHeading";
    public const string ActivityHistoryInboxItemHeadingFormat =
        "ActivityHistoryInboxItemHeadingFormat";
    public const string ActivityHistoryInboxItemLoading =
        "ActivityHistoryInboxItemLoading";
    public const string ActivityHistoryInboxItemEmpty =
        "ActivityHistoryInboxItemEmpty";
    public const string ActivityHistoryInboxItemFailed =
        "ActivityHistoryInboxItemFailed";
    public const string ActivityHistoryInboxItemFoundFormat =
        "ActivityHistoryInboxItemFoundFormat";
    public const string ActivityHistoryInboxItemLimitedFormat =
        "ActivityHistoryInboxItemLimitedFormat";
    public const string ActivityHistoryInboxItemLoadMore =
        "ActivityHistoryInboxItemLoadMore";
    public const string ActivityHistoryInboxItemLoadingMore =
        "ActivityHistoryInboxItemLoadingMore";
    public const string ActivityHistoryInboxItemNoOlder =
        "ActivityHistoryInboxItemNoOlder";
    public const string ActivityHistoryInboxItemLoadedMoreFormat =
        "ActivityHistoryInboxItemLoadedMoreFormat";
    public const string ActivityHistoryInboxItemLoadedMoreLimitedFormat =
        "ActivityHistoryInboxItemLoadedMoreLimitedFormat";
    public const string ActivityHistoryInboxItemLoadMoreFailed =
        "ActivityHistoryInboxItemLoadMoreFailed";
    public const string ActivityHistoryInboxItemContinuationUnavailable =
        "ActivityHistoryInboxItemContinuationUnavailable";
    public const string ActivityHistoryRetryWorking =
        "ActivityHistoryRetryWorking";
    public const string ActivityHistoryRetryUnavailable =
        "ActivityHistoryRetryUnavailable";
    public const string ActivityHistoryRetryRefreshFailed =
        "ActivityHistoryRetryRefreshFailed";
    public const string ActivityHistoryRetryFailed =
        "ActivityHistoryRetryFailed";
    public const string ActivityHistoryLookupRetryQueuedFormat =
        "ActivityHistoryLookupRetryQueuedFormat";
    public const string ActivityHistoryLookupRetryActiveFormat =
        "ActivityHistoryLookupRetryActiveFormat";
    public const string ActivityHistoryLookupNewRetryJobActionFormat =
        "ActivityHistoryLookupNewRetryJobActionFormat";
    public const string ActivityHistoryLookupNewRetryJobUnavailable =
        "ActivityHistoryLookupNewRetryJobUnavailable";
    public const string ActivityHistoryOutputHandoffAccepted =
        "ActivityHistoryOutputHandoffAccepted";
    public const string ActivityHistoryOutputOpenUnavailable =
        "ActivityHistoryOutputOpenUnavailable";
    public const string ActivityHistoryOutputOpenStale =
        "ActivityHistoryOutputOpenStale";
    public const string ActivityHistoryOutputOpenRejected =
        "ActivityHistoryOutputOpenRejected";
    public const string ActivityHistoryOutputOpenFailed =
        "ActivityHistoryOutputOpenFailed";
    public const string ActivityHistoryAttemptFormat =
        "ActivityHistoryAttemptFormat";
    public const string ActivityHistoryEnqueuedFormat =
        "ActivityHistoryEnqueuedFormat";
    public const string ActivityHistoryEnqueuedUnknown =
        "ActivityHistoryEnqueuedUnknown";
    public const string ActivityHistoryTimingFormat =
        "ActivityHistoryTimingFormat";
    public const string ActivityHistoryStepFormat =
        "ActivityHistoryStepFormat";
    public const string ActivityHistoryOutputFormat =
        "ActivityHistoryOutputFormat";
    public const string ActivityHistoryOutputUnknown =
        "ActivityHistoryOutputUnknown";
    public const string ActivityHistoryOutputUnconfirmed =
        "ActivityHistoryOutputUnconfirmed";
    public const string ActivityHistoryOutputValid =
        "ActivityHistoryOutputValid";
    public const string ActivityHistoryOutputSuperseded =
        "ActivityHistoryOutputSuperseded";
    public const string ActivityHistoryRowIssueFormat =
        "ActivityHistoryRowIssueFormat";
    public const string ActivityHistoryRowAccessibleNameFormat =
        "ActivityHistoryRowAccessibleNameFormat";
    public const string ActivityHistoryPageInvalid =
        "ActivityHistoryPageInvalid";
    public const string ActivityNavigationMissing =
        "ActivityNavigationMissing";
    public const string ActivityNavigationFailed =
        "ActivityNavigationFailed";
    public const string ActivityNavigationShuttingDown =
        "ActivityNavigationShuttingDown";
    public const string ActivityNavigationMetadataFailed =
        "ActivityNavigationMetadataFailed";
    public const string StorageUsageHeading = "StorageUsageHeading";
    public const string StorageUsageDescription = "StorageUsageDescription";
    public const string StorageUsageRefresh = "StorageUsageRefresh";
    public const string StorageUsagePrompt = "StorageUsagePrompt";
    public const string StorageUsageLoading = "StorageUsageLoading";
    public const string StorageUsageComplete = "StorageUsageComplete";
    public const string StorageUsagePartial = "StorageUsagePartial";
    public const string StorageUsageFailed = "StorageUsageFailed";
    public const string StorageUsageClosing = "StorageUsageClosing";
    public const string StorageUsageRefreshCanceled =
        "StorageUsageRefreshCanceled";
    public const string StorageUsageCancellationFailed =
        "StorageUsageCancellationFailed";
    public const string StorageUsageRoleInbox = "StorageUsageRoleInbox";
    public const string StorageUsageRoleLibrary = "StorageUsageRoleLibrary";
    public const string StorageUsageRoleWork = "StorageUsageRoleWork";
    public const string StorageUsageRoleLogs = "StorageUsageRoleLogs";
    public const string StorageUsageRoleSoftware = "StorageUsageRoleSoftware";
    public const string StorageUsageRoleCache = "StorageUsageRoleCache";
    public const string StorageUsageRoleDatabase = "StorageUsageRoleDatabase";
    public const string StorageUsageRoleDatabaseWal =
        "StorageUsageRoleDatabaseWal";
    public const string StorageUsageRoleDatabaseShm =
        "StorageUsageRoleDatabaseShm";
    public const string StorageUsageKindDirectory =
        "StorageUsageKindDirectory";
    public const string StorageUsageKindFile = "StorageUsageKindFile";
    public const string StorageUsageStatusComplete =
        "StorageUsageStatusComplete";
    public const string StorageUsageStatusPartial =
        "StorageUsageStatusPartial";
    public const string StorageUsageStatusMissing =
        "StorageUsageStatusMissing";
    public const string StorageUsageStatusUnreadable =
        "StorageUsageStatusUnreadable";
    public const string StorageUsageStatusNotConfigured =
        "StorageUsageStatusNotConfigured";
    public const string StorageUsageStatusUnknown =
        "StorageUsageStatusUnknown";
    public const string StorageUsageUnknownValue =
        "StorageUsageUnknownValue";
    public const string StorageUsagePathFormat = "StorageUsagePathFormat";
    public const string StorageUsagePathUnknown =
        "StorageUsagePathUnknown";
    public const string StorageUsageLogicalBytesFormat =
        "StorageUsageLogicalBytesFormat";
    public const string StorageUsageLogicalBytesUnknown =
        "StorageUsageLogicalBytesUnknown";
    public const string StorageUsageDeltaFormat =
        "StorageUsageDeltaFormat";
    public const string StorageUsageCountsFormat =
        "StorageUsageCountsFormat";
    public const string StorageUsageSkippedLinksFormat =
        "StorageUsageSkippedLinksFormat";
    public const string StorageUsageLimitsFormat =
        "StorageUsageLimitsFormat";
    public const string StorageUsageLimitFileCount =
        "StorageUsageLimitFileCount";
    public const string StorageUsageLimitDirectoryCount =
        "StorageUsageLimitDirectoryCount";
    public const string StorageUsageLimitDepth = "StorageUsageLimitDepth";
    public const string StorageUsageLimitElapsed =
        "StorageUsageLimitElapsed";
    public const string StorageUsageRowAccessibleNameFormat =
        "StorageUsageRowAccessibleNameFormat";
    public const string StorageUsageVolumesHeading =
        "StorageUsageVolumesHeading";
    public const string StorageUsageVolumeCapacityFormat =
        "StorageUsageVolumeCapacityFormat";
    public const string StorageUsageVolumeAvailableFormat =
        "StorageUsageVolumeAvailableFormat";
    public const string StorageUsageVolumeUnknown =
        "StorageUsageVolumeUnknown";
    public const string StorageUsageVolumeAccessibleNameFormat =
        "StorageUsageVolumeAccessibleNameFormat";
    public const string StorageUsageOverlapsHeading =
        "StorageUsageOverlapsHeading";
    public const string StorageUsageOverlapFormat =
        "StorageUsageOverlapFormat";
    public const string StorageUsageOverlapSameTarget =
        "StorageUsageOverlapSameTarget";
    public const string StorageUsageOverlapFirstContainsSecond =
        "StorageUsageOverlapFirstContainsSecond";
    public const string StorageUsageOverlapSecondContainsFirst =
        "StorageUsageOverlapSecondContainsFirst";
    public const string StorageUsageOverlapUnknown =
        "StorageUsageOverlapUnknown";
    public const string StorageUsageIssuesHeading =
        "StorageUsageIssuesHeading";
    public const string StorageUsageIssueFormat =
        "StorageUsageIssueFormat";
    public const string StorageUsageEmptyRows = "StorageUsageEmptyRows";
    public const string StorageUsageOpenFolder = "StorageUsageOpenFolder";
    public const string StorageUsageOpenFolderAccessibleNameFormat =
        "StorageUsageOpenFolderAccessibleNameFormat";
    public const string StorageUsageOpenFolderUnavailable =
        "StorageUsageOpenFolderUnavailable";
    public const string StorageUsageOpenFolderFailed =
        "StorageUsageOpenFolderFailed";
    public const string LibrarySavedViewsNameLabel =
        "LibrarySavedViewsNameLabel";
    public const string LibrarySavedViewsNamePlaceholder =
        "LibrarySavedViewsNamePlaceholder";
    public const string LibrarySavedViewsNameFilterLabel =
        "LibrarySavedViewsNameFilterLabel";
    public const string LibrarySavedViewsNameFilterPlaceholder =
        "LibrarySavedViewsNameFilterPlaceholder";
    public const string LibrarySavedViewsClearNameFilter =
        "LibrarySavedViewsClearNameFilter";
    public const string LibrarySavedViewsVisibleCount =
        "LibrarySavedViewsVisibleCount";
    public const string LibrarySavedViewsVisibleCountFormat =
        "LibrarySavedViewsVisibleCountFormat";
    public const string LibrarySavedViewsNameFilterEmpty =
        "LibrarySavedViewsNameFilterEmpty";
    public const string LibrarySavedViewsUnavailable =
        "LibrarySavedViewsUnavailable";
    public const string LibrarySavedViewsLoaded =
        "LibrarySavedViewsLoaded";
    public const string LibrarySavedViewsSavedFormat =
        "LibrarySavedViewsSavedFormat";
    public const string LibrarySavedViewsDeletedFormat =
        "LibrarySavedViewsDeletedFormat";
    public const string LibrarySavedViewsAppliedFormat =
        "LibrarySavedViewsAppliedFormat";
    public const string LibraryFilterAppliedRefreshFailed =
        "LibraryFilterAppliedRefreshFailed";
    public const string LibraryFilterAppliedRefreshIncomplete =
        "LibraryFilterAppliedRefreshIncomplete";
    public const string LibrarySavedViewsBlocked =
        "LibrarySavedViewsBlocked";
    public const string LibrarySavedViewsNotFound =
        "LibrarySavedViewsNotFound";
    public const string LibrarySavedViewsVersionConflict =
        "LibrarySavedViewsVersionConflict";
    public const string LibrarySavedViewsOnlyInapplicable =
        "LibrarySavedViewsOnlyInapplicable";
    public const string LibrarySavedViewsInapplicableCount =
        "LibrarySavedViewsInapplicableCount";
    public const string LibrarySavedViewsInapplicableCountFormat =
        "LibrarySavedViewsInapplicableCountFormat";
    public const string LibrarySavedViewsInapplicableEmpty =
        "LibrarySavedViewsInapplicableEmpty";
    public const string LibrarySavedViewsFailedFormat =
        "LibrarySavedViewsFailedFormat";
    public const string LibrarySavedViewsStateSupported =
        "LibrarySavedViewsStateSupported";
    public const string LibrarySavedViewsStateUnknownDefinitionVersion =
        "LibrarySavedViewsStateUnknownDefinitionVersion";
    public const string LibrarySavedViewsStateInvalidDefinition =
        "LibrarySavedViewsStateInvalidDefinition";
    public const string LibrarySavedViewsStateMissingReferences =
        "LibrarySavedViewsStateMissingReferences";
    public const string LibrarySavedViewsStateReferenceValidationFailed =
        "LibrarySavedViewsStateReferenceValidationFailed";
    public const string LibrarySavedViewsActiveOnly =
        "LibrarySavedViewsActiveOnly";
    public const string LibrarySavedViewsPreviewHeading =
        "LibrarySavedViewsPreviewHeading";
    public const string LibrarySavedViewsPreviewValueAutomationName =
        "LibrarySavedViewsPreviewValueAutomationName";
    public const string LibrarySavedViewsPreviewNoAdditionalFilters =
        "LibrarySavedViewsPreviewNoAdditionalFilters";
    public const string LibrarySavedViewsPreviewSearchFormat =
        "LibrarySavedViewsPreviewSearchFormat";
    public const string LibrarySavedViewsPreviewAuthorCountFormat =
        "LibrarySavedViewsPreviewAuthorCountFormat";
    public const string LibrarySavedViewsPreviewSeriesSpecified =
        "LibrarySavedViewsPreviewSeriesSpecified";
    public const string LibrarySavedViewsPreviewTagCountFormat =
        "LibrarySavedViewsPreviewTagCountFormat";
    public const string LibrarySavedViewsInvalidAuthorFormat =
        "LibrarySavedViewsInvalidAuthorFormat";
    public const string LibrarySavedViewsInvalidSeriesFormat =
        "LibrarySavedViewsInvalidSeriesFormat";
    public const string LibrarySavedViewsInvalidTagFormat =
        "LibrarySavedViewsInvalidTagFormat";
    public const string LibrarySavedViewsInvalidReferenceAccessibleFormat =
        "LibrarySavedViewsInvalidReferenceAccessibleFormat";
    public const string LibrarySavedViewsReferenceRepairHelp =
        "LibrarySavedViewsReferenceRepairHelp";
    public const string LibrarySavedViewsReferenceRepairConfirmTitle =
        "LibrarySavedViewsReferenceRepairConfirmTitle";
    public const string LibrarySavedViewsReferenceRepairConfirmFormat =
        "LibrarySavedViewsReferenceRepairConfirmFormat";
    public const string LibrarySavedViewsReferencesConfirmFormat =
        "LibrarySavedViewsReferencesConfirmFormat";
    public const string LibrarySavedViewsReferenceRepairConfirmPrimary =
        "LibrarySavedViewsReferenceRepairConfirmPrimary";
    public const string LibrarySavedViewsReferenceRepairConfirmCancel =
        "LibrarySavedViewsReferenceRepairConfirmCancel";
    public const string LibrarySavedViewsReferencesRemovedFormat =
        "LibrarySavedViewsReferencesRemovedFormat";
    public const string LibrarySavedViewsCommittedRefreshFailedFormat =
        "LibrarySavedViewsCommittedRefreshFailedFormat";
    public const string LibrarySavedViewsReferenceRemovedFormat =
        "LibrarySavedViewsReferenceRemovedFormat";
    public const string LibrarySavedViewsReferenceInspectionLoading =
        "LibrarySavedViewsReferenceInspectionLoading";
    public const string LibrarySavedViewsReferenceNoLongerInvalid =
        "LibrarySavedViewsReferenceNoLongerInvalid";
    public const string LibrarySavedViewsPreviewSortFormat =
        "LibrarySavedViewsPreviewSortFormat";
    public const string LibrarySavedViewsSortCreatedAt =
        "LibrarySavedViewsSortCreatedAt";
    public const string LibrarySavedViewsSortDisplayName =
        "LibrarySavedViewsSortDisplayName";
    public const string LibrarySavedViewsSortActualFilename =
        "LibrarySavedViewsSortActualFilename";
    public const string LibrarySavedViewsSortMediaKind =
        "LibrarySavedViewsSortMediaKind";
    public const string LibrarySavedViewsSortAscending =
        "LibrarySavedViewsSortAscending";
    public const string LibrarySavedViewsSortDescending =
        "LibrarySavedViewsSortDescending";
    public const string ManagedMigrationHeading = "ManagedMigrationHeading";
    public const string ManagedMigrationDescription =
        "ManagedMigrationDescription";
    public const string ManagedMigrationParentDirectoryLabel =
        "ManagedMigrationParentDirectoryLabel";
    public const string ManagedMigrationParentDirectoryAccessibleName =
        "ManagedMigrationParentDirectoryAccessibleName";
    public const string ManagedMigrationParentDirectoryPlaceholder =
        "ManagedMigrationParentDirectoryPlaceholder";
    public const string ManagedMigrationChooseParent =
        "ManagedMigrationChooseParent";
    public const string ManagedMigrationChooseParentTitle =
        "ManagedMigrationChooseParentTitle";
    public const string ManagedMigrationDirectoryNameLabel =
        "ManagedMigrationDirectoryNameLabel";
    public const string ManagedMigrationDirectoryNamePlaceholder =
        "ManagedMigrationDirectoryNamePlaceholder";
    public const string ManagedMigrationRelocate =
        "ManagedMigrationRelocate";
    public const string ManagedMigrationManagedOnly =
        "ManagedMigrationManagedOnly";
    public const string ManagedMigrationPrompt = "ManagedMigrationPrompt";
    public const string ManagedMigrationFolderPickFailed =
        "ManagedMigrationFolderPickFailed";
    public const string ManagedMigrationInProgress =
        "ManagedMigrationInProgress";
    public const string ManagedMigrationCompleted =
        "ManagedMigrationCompleted";
    public const string ManagedMigrationDeclined =
        "ManagedMigrationDeclined";
    public const string ManagedMigrationCancelled =
        "ManagedMigrationCancelled";
    public const string ManagedMigrationFailed = "ManagedMigrationFailed";
    public const string ManagedMigrationMaintenanceInProgress =
        "ManagedMigrationMaintenanceInProgress";
    public const string ManagedMigrationOtherWriterPresent =
        "ManagedMigrationOtherWriterPresent";
    public const string ManagedMigrationOtherWriterPresentAfterSeal =
        "ManagedMigrationOtherWriterPresentAfterSeal";
    public const string ManagedMigrationSourceWriterUnavailable =
        "ManagedMigrationSourceWriterUnavailable";
    public const string ManagedMigrationPreflightUnavailable =
        "ManagedMigrationPreflightUnavailable";
    public const string ManagedMigrationFailureFormat =
        "ManagedMigrationFailureFormat";
    public const string ManagedMigrationCleanupFailureCountFormat =
        "ManagedMigrationCleanupFailureCountFormat";
    public const string ManagedMigrationUnknownValue =
        "ManagedMigrationUnknownValue";
    public const string ManagedMigrationOutcomeFormat =
        "ManagedMigrationOutcomeFormat";
    public const string ManagedMigrationOwnershipFormat =
        "ManagedMigrationOwnershipFormat";
    public const string ManagedMigrationReceiptPathFormat =
        "ManagedMigrationReceiptPathFormat";
    public const string ManagedMigrationReceiptStateFormat =
        "ManagedMigrationReceiptStateFormat";
    public const string ManagedMigrationReceiptFinalizeFormat =
        "ManagedMigrationReceiptFinalizeFormat";
    public const string ManagedMigrationNoUndo = "ManagedMigrationNoUndo";
    public const string ManagedMigrationYes = "ManagedMigrationYes";
    public const string ManagedMigrationNo = "ManagedMigrationNo";
    public const string ManagedMigrationOutcomeCompleted =
        "ManagedMigrationOutcomeCompleted";
    public const string ManagedMigrationOutcomeDeclined =
        "ManagedMigrationOutcomeDeclined";
    public const string ManagedMigrationOwnershipOld =
        "ManagedMigrationOwnershipOld";
    public const string ManagedMigrationOwnershipNew =
        "ManagedMigrationOwnershipNew";
    public const string ManagedMigrationOwnershipMissing =
        "ManagedMigrationOwnershipMissing";
    public const string ManagedMigrationOwnershipUnknown =
        "ManagedMigrationOwnershipUnknown";
    public const string ManagedMigrationReviewTitle =
        "ManagedMigrationReviewTitle";
    public const string ManagedMigrationMaintenanceBeginTitle =
        "ManagedMigrationMaintenanceBeginTitle";
    public const string ManagedMigrationMaintenanceBeginMessageName =
        "ManagedMigrationMaintenanceBeginMessageName";
    public const string ManagedMigrationMaintenanceBeginMessage =
        "ManagedMigrationMaintenanceBeginMessage";
    public const string ManagedMigrationMaintenanceBeginConfirm =
        "ManagedMigrationMaintenanceBeginConfirm";
    public const string ManagedMigrationMaintenanceBeginCancel =
        "ManagedMigrationMaintenanceBeginCancel";
    public const string ManagedMigrationMaintenanceNotStarted =
        "ManagedMigrationMaintenanceNotStarted";
    public const string ManagedMigrationReviewDialogName =
        "ManagedMigrationReviewDialogName";
    public const string ManagedMigrationReviewFactsName =
        "ManagedMigrationReviewFactsName";
    public const string ManagedMigrationReviewWarning =
        "ManagedMigrationReviewWarning";
    public const string ManagedMigrationReviewConfirm =
        "ManagedMigrationReviewConfirm";
    public const string ManagedMigrationReviewDecline =
        "ManagedMigrationReviewDecline";
    public const string ManagedMigrationSourceReopenTitle =
        "ManagedMigrationSourceReopenTitle";
    public const string ManagedMigrationSourceReopenMessageName =
        "ManagedMigrationSourceReopenMessageName";
    public const string ManagedMigrationSourceReopenMessage =
        "ManagedMigrationSourceReopenMessage";
    public const string ManagedMigrationSourceReopenConfirm =
        "ManagedMigrationSourceReopenConfirm";
    public const string ManagedMigrationSourceReopenCancel =
        "ManagedMigrationSourceReopenCancel";
    public const string ManagedMigrationRecoveryHeading =
        "ManagedMigrationRecoveryHeading";
    public const string ManagedMigrationRecoveryDescription =
        "ManagedMigrationRecoveryDescription";
    public const string ManagedMigrationRecoveryRefresh =
        "ManagedMigrationRecoveryRefresh";
    public const string ManagedMigrationRecoveryResume =
        "ManagedMigrationRecoveryResume";
    public const string ManagedMigrationRecoveryReady =
        "ManagedMigrationRecoveryReady";
    public const string ManagedMigrationRecoveryUnavailable =
        "ManagedMigrationRecoveryUnavailable";
    public const string ManagedMigrationRecoveryLoading =
        "ManagedMigrationRecoveryLoading";
    public const string ManagedMigrationRecoveryNone =
        "ManagedMigrationRecoveryNone";
    public const string ManagedMigrationRecoveryListLoaded =
        "ManagedMigrationRecoveryListLoaded";
    public const string ManagedMigrationRecoveryRunning =
        "ManagedMigrationRecoveryRunning";
    public const string ManagedMigrationRecoveryCompleted =
        "ManagedMigrationRecoveryCompleted";
    public const string ManagedMigrationRecoveryCancelled =
        "ManagedMigrationRecoveryCancelled";
    public const string ManagedMigrationRecoveryFailed =
        "ManagedMigrationRecoveryFailed";
    public const string ManagedMigrationRecoveryCandidateFormat =
        "ManagedMigrationRecoveryCandidateFormat";
    public const string ManagedMigrationRecoveryFactsFormat =
        "ManagedMigrationRecoveryFactsFormat";
    public const string ManagedMigrationRecoveryRootsFormat =
        "ManagedMigrationRecoveryRootsFormat";
    public const string ManagedMigrationRecoveryBlocksFormat =
        "ManagedMigrationRecoveryBlocksFormat";
    public const string ManagedMigrationRecoveryNoBlocks =
        "ManagedMigrationRecoveryNoBlocks";
    public const string ManagedMigrationRecoveryOutcomeFormat =
        "ManagedMigrationRecoveryOutcomeFormat";
    public const string ManagedMigrationRecoveryEpochFormat =
        "ManagedMigrationRecoveryEpochFormat";
    public const string ManagedMigrationRecoveryCheckpointFormat =
        "ManagedMigrationRecoveryCheckpointFormat";
    public const string ManagedMigrationRecoveryReleasedFormat =
        "ManagedMigrationRecoveryReleasedFormat";
    public const string ManagedMigrationRecoveryFailureFormat =
        "ManagedMigrationRecoveryFailureFormat";
    public const string ManagedMigrationRecoveryReviewTitle =
        "ManagedMigrationRecoveryReviewTitle";
    public const string ManagedMigrationRecoveryReviewFactsName =
        "ManagedMigrationRecoveryReviewFactsName";
    public const string ManagedMigrationRecoveryReviewWarning =
        "ManagedMigrationRecoveryReviewWarning";
    public const string ManagedMigrationRecoveryResumeTarget =
        "ManagedMigrationRecoveryResumeTarget";
    public const string ManagedMigrationRecoveryReopenSource =
        "ManagedMigrationRecoveryReopenSource";
    public const string ManagedMigrationRecoveryLeavePending =
        "ManagedMigrationRecoveryLeavePending";
    public const string ManagedMigrationRecoveryOwnershipFormat =
        "ManagedMigrationRecoveryOwnershipFormat";
    public const string ManagedMigrationRecoveryRegistryFormat =
        "ManagedMigrationRecoveryRegistryFormat";
    public const string ManagedMigrationRecoveryInventoryFormat =
        "ManagedMigrationRecoveryInventoryFormat";
    public const string ManagedMigrationRecoverySourceDatabaseFormat =
        "ManagedMigrationRecoverySourceDatabaseFormat";
    public const string ManagedMigrationRecoveryTargetDatabaseFormat =
        "ManagedMigrationRecoveryTargetDatabaseFormat";
    public const string ManagedMigrationRecoveryMigrationsFormat =
        "ManagedMigrationRecoveryMigrationsFormat";
    public const string ManagedMigrationRecoverySourceHostClosedFormat =
        "ManagedMigrationRecoverySourceHostClosedFormat";
    public const string ManagedMigrationRecoveryPublicationUnknownFormat =
        "ManagedMigrationRecoveryPublicationUnknownFormat";
    public const string ManagedMigrationReviewIdFormat =
        "ManagedMigrationReviewIdFormat";
    public const string ManagedMigrationReviewSpaceIdFormat =
        "ManagedMigrationReviewSpaceIdFormat";
    public const string ManagedMigrationReviewSourceRootFormat =
        "ManagedMigrationReviewSourceRootFormat";
    public const string ManagedMigrationReviewTargetRootFormat =
        "ManagedMigrationReviewTargetRootFormat";
    public const string ManagedMigrationReviewSourceIdentityFormat =
        "ManagedMigrationReviewSourceIdentityFormat";
    public const string ManagedMigrationReviewTargetIdentityFormat =
        "ManagedMigrationReviewTargetIdentityFormat";
    public const string ManagedMigrationReviewDescriptorFormat =
        "ManagedMigrationReviewDescriptorFormat";
    public const string ManagedMigrationReviewRegistryFormat =
        "ManagedMigrationReviewRegistryFormat";
    public const string ManagedMigrationReviewInventoryFormat =
        "ManagedMigrationReviewInventoryFormat";
    public const string ManagedMigrationReviewSourceDatabaseFormat =
        "ManagedMigrationReviewSourceDatabaseFormat";
    public const string ManagedMigrationReviewTargetDatabaseFormat =
        "ManagedMigrationReviewTargetDatabaseFormat";
    public const string ManagedMigrationReviewMigrationsFormat =
        "ManagedMigrationReviewMigrationsFormat";
    public const string ManagedMigrationReviewMaintenanceEpochFormat =
        "ManagedMigrationReviewMaintenanceEpochFormat";
    public const string ManagedMigrationReviewUnknownNote =
        "ManagedMigrationReviewUnknownNote";
    public const string ManagedMigrationNoMigrations =
        "ManagedMigrationNoMigrations";
}

public interface IUiStringProvider
{
    string Get(string key);
}

public sealed class InMemoryUiStringProvider(
    IReadOnlyDictionary<string, string> values) : IUiStringProvider
{
    public string Get(string key) =>
        values.TryGetValue(key, out string? value)
            && !string.IsNullOrEmpty(value)
            ? value
            : throw new KeyNotFoundException(
                $"Missing UI string resource: {key}");
}

public sealed class MrtUiStringProvider : IUiStringProvider
{
    private readonly ResourceContext? _context;
    private readonly ResourceMap? _resources;
    private readonly string? _initializationErrorType;
    private readonly int? _initializationErrorHResult;

    public MrtUiStringProvider() : this(null, null)
    {
    }

    public MrtUiStringProvider(
        string? productPriPath,
        string? resourceLanguage)
    {
        try
        {
            var manager = string.IsNullOrWhiteSpace(productPriPath)
                ? new ResourceManager()
                : new ResourceManager(productPriPath);
            _context = manager.CreateResourceContext();
            if (!string.IsNullOrWhiteSpace(resourceLanguage))
            {
                _context.QualifierValues[
                    KnownResourceQualifierName.Language] = resourceLanguage;
            }
            _resources = manager.MainResourceMap.GetSubtree("Resources");
        }
        catch (Exception exception)
        {
            _context = null;
            _resources = null;
            _initializationErrorType = exception.GetType().FullName;
            _initializationErrorHResult = exception.HResult;
        }
    }

    public string Get(string key)
    {
        MrtResourceLookupResult lookup = LookupRaw(key);
        if (lookup.State == MrtResourceLookupState.Found)
        {
            return lookup.Value!;
        }

        return UiStringFallback.Get(key);
    }

    public MrtResourceLookupResult LookupRaw(string logicalKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalKey);
        string lookupPath = ToResourceLookupPath(logicalKey);
        if (_resources is null || _context is null)
        {
            return new(
                logicalKey,
                lookupPath,
                MrtResourceLookupState.Unavailable,
                null,
                _initializationErrorType ?? "MrtUnavailable",
                _initializationErrorHResult);
        }

        try
        {
            string? value =
                _resources.TryGetValue(lookupPath, _context)?.ValueAsString;
            return new(
                logicalKey,
                lookupPath,
                string.IsNullOrEmpty(value)
                    ? MrtResourceLookupState.Missing
                    : MrtResourceLookupState.Found,
                value,
                null,
                null);
        }
        catch (Exception exception)
        {
            return new(
                logicalKey,
                lookupPath,
                MrtResourceLookupState.Unavailable,
                null,
                exception.GetType().FullName,
                exception.HResult);
        }
    }

    public static string ToResourceLookupPath(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var path = new StringBuilder(key.Length);
        bool inQualifier = false;
        foreach (char value in key)
        {
            if (value == '[')
            {
                inQualifier = true;
            }
            else if (value == ']')
            {
                inQualifier = false;
            }

            path.Append(value == '.' && !inQualifier ? '/' : value);
        }

        return path.ToString();
    }
}

public enum MrtResourceLookupState
{
    Found,
    Missing,
    Unavailable
}

public sealed record MrtResourceLookupResult(
    string LogicalKey,
    string LookupPath,
    MrtResourceLookupState State,
    string? Value,
    string? ErrorType,
    int? ErrorHResult);

internal static class UiStringFallback
{
    private static readonly IReadOnlyDictionary<string, string> Values =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UiTextKey.DataSpacesTabTitle] = "Data & spaces",
            [UiTextKey.DataSpacesTabAutomationName] =
                "Data and spaces settings tab",
            [UiTextKey.DataSpacesHeading] = "Data and spaces",
            [UiTextKey.DataSpacesDescription] =
                "Review the current data location, available spaces, "
                + "or create a new blank space.",
            [UiTextKey.DataSpacesCurrentHeading] = "Current space",
            [UiTextKey.DataSpacesCurrentNameLabel] = "Space",
            [UiTextKey.DataSpacesCurrentIdLabel] = "Space ID",
            [UiTextKey.DataSpacesCurrentRootLabel] = "Data root",
            [UiTextKey.DataSpacesCurrentDatabaseLabel] = "Database",
            [UiTextKey.DataSpacesCurrentLogsLabel] = "Logs",
            [UiTextKey.DataSpacesCurrentWorkLabel] = "Working directory",
            [UiTextKey.DataSpacesLegacyName] = "Legacy workspace",
            [UiTextKey.DataSpacesUnassigned] = "Not assigned",
            [UiTextKey.DataProtectionHeading] = "Backup and restore",
            [UiTextKey.DataProtectionDescription] =
                "Create a consistent snapshot of the current space or restore a reviewed backup into a "
                + "new space.",
            [UiTextKey.DataProtectionBackupHeading] = "Create a backup",
            [UiTextKey.DataProtectionBackupDescription] =
                "Metadata-only is the default. Selected-original backups include only library files "
                + "you explicitly choose.",
            [UiTextKey.DataProtectionBackupIntentLabel] = "Backup contents",
            [UiTextKey.DataProtectionBackupMetadataOnly] = "Metadata only",
            [UiTextKey.DataProtectionBackupSelectedOriginals] = "Metadata and selected originals",
            [UiTextKey.DataProtectionBackupDestinationParentLabel] = "Backup parent folder",
            [UiTextKey.DataProtectionBackupDirectoryNameLabel] = "Backup folder name",
            [UiTextKey.DataProtectionChooseFolder] = "Choose…",
            [UiTextKey.DataProtectionBackupSearchPlaceholder] =
                "Search library files for selected-original backup",
            [UiTextKey.DataProtectionRefreshBackupCandidates] = "Search library",
            [UiTextKey.DataProtectionLoadMoreBackupCandidates] = "Load more",
            [UiTextKey.DataProtectionCandidatesPageFormat] =
                "Loaded {0} of {1} matching library files.",
            [UiTextKey.DataProtectionSelectedOriginalCountFormat] = "Selected originals: {0}",
            [UiTextKey.DataProtectionSelectedOriginalsHeading] = "Selected for this backup",
            [UiTextKey.DataProtectionNoSelectedOriginals] = "No originals are selected yet.",
            [UiTextKey.DataProtectionRemoveSelectedOriginal] = "Remove",
            [UiTextKey.DataProtectionRemoveSelectedOriginalAccessibleNameFormat] =
                "Remove {0} from this backup",
            [UiTextKey.DataProtectionClearSelectedOriginals] = "Clear selected originals",
            [UiTextKey.DataProtectionSelectedOriginalLimitFormat] =
                "At most {0:N0} originals can be selected for one backup.",
            [UiTextKey.DataProtectionSearchChangedRefreshRequired] =
                "The search text changed. Choose Search library to refresh candidates; current "
                + "selections are retained.",
            [UiTextKey.DataProtectionNoOriginalCandidates] =
                "No matching library files were returned.",
            [UiTextKey.DataProtectionCreateBackup] = "Create backup",
            [UiTextKey.DataProtectionCancelBackup] = "Cancel backup",
            [UiTextKey.DataProtectionBackupInProgress] =
                "Creating the backup. You can cancel before publication.",
            [UiTextKey.DataProtectionBackupCancelling] =
                "Cancellation requested. If the backup has already been published, it will be kept.",
            [UiTextKey.DataProtectionBackupCancelledBeforeStart] =
                "Backup creation was canceled before it started.",
            [UiTextKey.DataProtectionBackupCancelledByHost] =
                "The current Host canceled this operation, so no completed backup result was returned. "
                + "Check the selected backup location before retrying.",
            [UiTextKey.DataProtectionBackupCancelledBeforePublishFormat] =
                "Backup creation was canceled before publication at phase {0}. Partial staging data "
                + "may remain at the selected backup location.",
            [UiTextKey.DataProtectionBackupCancelNoCompletedResult] =
                "Backup creation was canceled and no completed backup result was returned. Check the "
                + "selected backup location before retrying.",
            [UiTextKey.DataProtectionBackupCancelPublicationUnknown] =
                "The cancellation request was received, but this operation could not confirm whether a "
                + "backup was published. Check the selected backup location before retrying.",
            [UiTextKey.DataProtectionBackupPublishedBeforeCancel] =
                "The backup was published and is kept; the cancellation request could not undo it.",
            [UiTextKey.DataProtectionBackupCleanupFailureFormat] =
                "Backup operation cleanup or release was not confirmed (phase: {0}; code: {1}).",
            [UiTextKey.DataProtectionBackupCreatedFormat] = "Backup created at {0}. Manifest: {1}",
            [UiTextKey.DataProtectionBackupCompletenessFormat] =
                "Completeness: {0}. Original issues: {1}.",
            [UiTextKey.DataProtectionBackupFailedFormat] = "Backup failed ({0}).",
            [UiTextKey.DataProtectionCandidateLoadFailedFormat] =
                "Could not search library files ({0}).",
            [UiTextKey.DataProtectionRestoreHeading] = "Restore into a new space",
            [UiTextKey.DataProtectionRestoreDescription] =
                "Inspect, stage, and prepare a backup first. Restore applies only after you review and "
                + "confirm that exact target and payload.",
            [UiTextKey.DataProtectionBackupManifestLabel] = "Backup manifest",
            [UiTextKey.DataProtectionChooseBackupManifest] = "Choose manifest…",
            [UiTextKey.DataProtectionRestoreTargetParentLabel] = "New-space parent folder",
            [UiTextKey.DataProtectionRestoreTargetDirectoryNameLabel] = "New-space folder name",
            [UiTextKey.DataProtectionRestoreNewSpaceNameLabel] = "New-space display name",
            [UiTextKey.DataProtectionRestoreCreationModeLabel] = "Space namespace action",
            [UiTextKey.DataProtectionRestoreModeExisting] = "Use existing namespace",
            [UiTextKey.DataProtectionRestoreModeBootstrap] = "Bootstrap new namespace",
            [UiTextKey.DataProtectionPrepareRestore] = "Inspect and prepare review",
            [UiTextKey.DataProtectionReviewHeading] = "Restore review",
            [UiTextKey.DataProtectionReviewOriginalsSummaryFormat] =
                "Backup source — {0}. {1}. Included originals {2}, omitted {3}. Omitted originals will "
                + "not be restored.",
            [UiTextKey.DataProtectionReviewSummaryFormat] =
                "Backup {0}; source manifest {1}; manifest SHA-256 {2}; source state {3}; completeness "
                + "{4}; sanitization {5}; reconfirmations {6}; original issues {7}.",
            [UiTextKey.DataProtectionReviewTargetFormat] =
                "Create {0} in {1} using folder {2}; namespace mode {3}.",
            [UiTextKey.DataProtectionRestoreConfirmationLabel] =
                "I reviewed this backup, target, and warnings and confirm the restore.",
            [UiTextKey.DataProtectionCancelRestoreReview] = "Cancel restore review",
            [UiTextKey.DataProtectionCancellingRestoreReview] =
                "Cancelling the review and releasing its staging resources…",
            [UiTextKey.DataProtectionRestoreReviewCancelled] =
                "Review cancelled. No restore was applied. Prepare a new review to continue.",
            [UiTextKey.DataProtectionPreparingRestore] =
                "Checking the backup and preparing the restore review…",
            [UiTextKey.DataProtectionApplyingRestore] =
                "Applying the reviewed restore to a new space…",
            [UiTextKey.DataProtectionApplyRestore] = "Apply reviewed restore",
            [UiTextKey.DataProtectionRestoreAppliedFormat] =
                "Restore applied to {0}. Space ID: {1}. Backup ID: {2}. Completeness: {3}. Original "
                + "issues: {4}. Use Open restored space below to request a separate window.",
            [UiTextKey.DataProtectionOpenRestoredSpace] = "Open restored space",
            [UiTextKey.DataProtectionOpenRestoredSpaceAccessibleName] = "Open restored space",
            [UiTextKey.DataProtectionOpenRestoredSpaceRequestedFormat] =
                "Open requested for restored space {0}. The new window opens separately from the "
                + "current window.",
            [UiTextKey.DataProtectionOpenRestoredSpaceFailedFormat] =
                "Could not request the restored space to open: {0}. The applied result is retained; "
                + "try again.",
            [UiTextKey.DataProtectionRestoreFailedFormat] = "Restore failed ({0}).",
            [UiTextKey.DataProtectionRestoreFailureFactsFormat] =
                "Phase: {0}. Backup: {1}. Registration: {2}. Space ID: {3}. Staging: {4}.",
            [UiTextKey.DataProtectionRestoreCleanupFailureFormat] =
                "Cleanup failed during {0} ({1}): {2}",
            [UiTextKey.DataProtectionReviewInvalidated] =
                "Input changed. Prepare and review the restore again.",
            [UiTextKey.DataProtectionReviewChangedDuringApply] =
                "Input changed while the restore was running. The displayed applied result belongs to "
                + "the previously reviewed target; prepare the current input again.",
            [UiTextKey.DataProtectionReviewStaleAfterPrepareFormat] =
                "Input changed before preparation completed. Nothing was applied. "
                + "The staging resources for the previous review were released ({0}).",
            [UiTextKey.DataProtectionReviewReady] =
                "Review prepared. Confirm this exact payload and target to apply.",
            [UiTextKey.DataProtectionFolderPickFailedFormat] = "Folder selection failed ({0}).",
            [UiTextKey.DataProtectionFilePickFailedFormat] = "File selection failed ({0}).",
            [UiTextKey.DataProtectionChooseBackupDestinationTitle] =
                "Choose the backup parent folder",
            [UiTextKey.DataProtectionChooseRestoreTargetTitle] =
                "Choose the new-space parent folder",
            [UiTextKey.DataProtectionChooseManifestTitle] = "Choose the backup manifest",
            [UiTextKey.DataProtectionBackupRequestHeading] =
                "Requested backup",
            [UiTextKey.DataProtectionBackupRequestDescription] =
                "This backup has not been created. The creation result and "
                + "manifest inspection determine what was actually backed up.",
            [UiTextKey.DataProtectionBackupRequestScopeFormat] =
                "Requested contents: {0}",
            [UiTextKey.DataProtectionBackupRequestOriginalCountFormat] =
                "Originals selected for this request: {0}",
            [UiTextKey.DataSpacesRefreshCatalog] = "Refresh spaces",
            [UiTextKey.DataSpacesCatalogHeading] = "Registered spaces",
            [UiTextKey.DataSpacesCatalogDescription] =
                "Names are labels only. A ready entry is checked again "
                + "when it is opened. You can also compare one registered "
                + "entry with one offline whole-space data root without "
                + "switching or registering it.",
            [UiTextKey.DataSpacesCatalogEmpty] =
                "No registered spaces were returned.",
            [UiTextKey.DataSpacesCatalogLoadedFormat] =
                "Loaded {0} registered spaces.",
            [UiTextKey.DataSpacesCatalogLoadFailedFormat] =
                "Could not read registered spaces ({0}).",
            [UiTextKey.DataSpacesNamespaceHealthy] = "Healthy",
            [UiTextKey.DataSpacesNamespaceMissing] = "Missing",
            [UiTextKey.DataSpacesNamespaceNotInitialized] =
                "Not initialized",
            [UiTextKey.DataSpacesNamespaceIncomplete] = "Incomplete",
            [UiTextKey.DataSpacesNamespaceCorrupt] = "Corrupt",
            [UiTextKey.DataSpacesNamespaceUnsupported] = "Unsupported",
            [UiTextKey.DataSpacesNamespaceChanged] = "Changed during check",
            [UiTextKey.DataSpacesNamespaceUnknown] = "Unknown",
            [UiTextKey.DataSpacesIntentRequiredFormat] =
                "Choose “{0}” to match the current space registry. If the registry has changed, refresh the list.",
            [UiTextKey.DataSpacesCreateRefreshRequired] =
                "Refresh the list of registered spaces before creating a space.",
            [UiTextKey.DataSpacesNamespaceCreateBlockedFormat] =
                "A space cannot be created while the namespace is {0} ({1}). "
                + "Refresh or repair the registry outside this page.",
            [UiTextKey.DataSpacesEntryReady] = "Ready",
            [UiTextKey.DataSpacesEntryUnavailable] = "Unavailable",
            [UiTextKey.DataSpacesEntryUnknown] = "Unknown",
            [UiTextKey.DataSpacesEntryAccessibleNameFormat] =
                "Space {0}, {1}, root {2}",
            [UiTextKey.DataSpacesUnverifiedName] = "Unnamed space",
            [UiTextKey.DataSpacesOpen] = "Open",
            [UiTextKey.DataSpacesOpenRequestedFormat] =
                "Open requested for {0} (space ID {1}). Wait for the managed window to appear.",
            [UiTextKey.DataSpacesOpenFailedFormat] =
                "The space could not be opened ({0}).",
            [UiTextKey.DataSpacesRename] = "Rename",
            [UiTextKey.DataSpacesRenameAutomationNameFormat] =
                "Rename the managed space {0}",
            [UiTextKey.DataSpacesRecoverRename] =
                "Recover rename",
            [UiTextKey.DataSpacesRecoverRenameAutomationNameFormat] =
                "Recover the interrupted rename of managed space {0}",
            [UiTextKey.DataSpacesPendingRenameFormat] =
                "Interrupted rename: {0} to {1}. Recover from the initiating "
                + "space {2}; operation {3}; state {4}.",
            [UiTextKey.DataSpacesRenameSucceededFormat] =
                "Renamed {0}. Space ID {1} and its data root are unchanged.",
            [UiTextKey.DataSpacesRenameFailedFormat] =
                "The managed space could not be renamed ({0}).",
            [UiTextKey.DataSpacesRenameRecoveryRequiredFormat] =
                "The rename needs explicit recovery ({0}). Refresh the catalog "
                + "and use Recover rename on the exact space.",
            [UiTextKey.DataSpacesRenamePreviewChanged] =
                "The catalog, current host, or target changed before confirmation. "
                + "No rename request was submitted; review the refreshed entry.",
            [UiTextKey.DataSpacesRenameRecoveryUnavailable] =
                "This interrupted rename cannot be recovered from its current "
                + "on-disk state. No changes were made.",
            [UiTextKey.DataSpacesRenameRecoverySucceededFormat] =
                "Finished recovery for {0}. Space ID {1} and its data root are unchanged.",
            [UiTextKey.DataSpacesRenameDialogTitle] =
                "Rename managed space",
            [UiTextKey.DataSpacesRenamePromptDescription] =
                "Review a display-name change for one other registered managed "
                + "space. The target must be closed. Nothing is changed until the "
                + "next confirmation.",
            [UiTextKey.DataSpacesRenameNewNameLabel] =
                "New display name",
            [UiTextKey.DataSpacesRenameNewNamePlaceholder] =
                "1-128 characters; leading and trailing spaces are not allowed",
            [UiTextKey.DataSpacesRenameNameInvalid] =
                "Enter a 1-128 character name without leading or trailing spaces "
                + "or control characters.",
            [UiTextKey.DataSpacesRenameReviewButton] =
                "Review rename",
            [UiTextKey.DataSpacesRenameCurrentHostLabel] =
                "Current managed host",
            [UiTextKey.DataSpacesRenameTargetLabel] =
                "Target managed space and data root",
            [UiTextKey.DataSpacesRenameFromToLabel] =
                "Display name",
            [UiTextKey.DataSpacesRenameOldDigestLabel] =
                "Current descriptor SHA-256",
            [UiTextKey.DataSpacesRenameNewDigestLabel] =
                "New descriptor SHA-256",
            [UiTextKey.DataSpacesRenameOperationIdLabel] =
                "Rename operation ID",
            [UiTextKey.DataSpacesRenameConfirmationTitle] =
                "Confirm managed space rename",
            [UiTextKey.DataSpacesRenameConfirmationWarning] =
                "Only the target space display name changes. The Space ID and "
                + "folder stay unchanged; the database and originals are not moved.",
            [UiTextKey.DataSpacesRenameConfirmButton] =
                "Rename space",
            [UiTextKey.DataSpacesRenameRecoveryDialogTitle] =
                "Recover interrupted managed space rename",
            [UiTextKey.DataSpacesRenameRecoveryWarning] =
                "Review the old-to-new display name and target Space ID. Continue "
                + "only if these facts match the interrupted rename. If the space "
                + "has already been renamed, recovery only clears the pending "
                + "recovery notice. If any information differs, recovery stops.",
            [UiTextKey.DataSpacesRenameRecoveryStateLabel] =
                "Recovery state",
            [UiTextKey.DataSpacesRenameRecoveryIntentShaLabel] =
                "Durable intent SHA-256",
            [UiTextKey.DataSpacesRenameRecoveryConfirmButton] =
                "Recover rename",
            [UiTextKey.DataSpacesCheckOfflineRoot] =
                "Check offline data root",
            [UiTextKey.DataSpacesCheckOfflineRootAutomationNameFormat] =
                "Check the offline data root for {0}",
            [UiTextKey.DataSpacesChooseOfflineRootTitle] =
                "Choose the offline data root to check",
            [UiTextKey.DataSpacesOfflineRootMatched] =
                "Match: the selected directory is the same physical data "
                + "root and its space.json matches the registered digest.",
            [UiTextKey.DataSpacesOfflineRootMismatch] =
                "Mismatch: the selected directory is not the same registered "
                + "whole-space data root.",
            [UiTextKey.DataSpacesOfflineRootUnknown] =
                "Unable to verify: the directory or registered snapshot was "
                + "unavailable or changed during the check.",
            [UiTextKey.DataSpacesOfflineRootCancelled] =
                "Cancelled. No match decision was made.",
            [UiTextKey.DataSpacesOfflineRootDetailsFormat] =
                "Selected directory: {0}" + Environment.NewLine
                + "Reason: {1}",
            [UiTextKey.DataSpacesOfflineRootFailedFormat] =
                "Offline data-root check failed ({0}).",
            [UiTextKey.DataSpacesCreateHeading] = "Create a blank space",
            [UiTextKey.DataSpacesCreateDescription] =
                "Creates a new managed space and initializes only its new database.",
            [UiTextKey.DataSpacesDisplayNameLabel] = "Display name",
            [UiTextKey.DataSpacesDisplayNamePlaceholder] =
                "For example, Work or Personal",
            [UiTextKey.DataSpacesParentDirectoryLabel] = "Parent folder",
            [UiTextKey.DataSpacesParentDirectoryPlaceholder] =
                "Choose or enter an existing absolute folder",
            [UiTextKey.DataSpacesDirectoryNameLabel] = "New folder name",
            [UiTextKey.DataSpacesDirectoryNamePlaceholder] =
                "A single new folder name",
            [UiTextKey.DataSpacesNamespaceIntentLabel] = "Namespace action",
            [UiTextKey.DataSpacesIntentExisting] = "Use existing namespace",
            [UiTextKey.DataSpacesIntentBootstrap] = "Bootstrap new namespace",
            [UiTextKey.DataSpacesBootstrapWarning] =
                "The space registry is missing or its state is unknown. "
                + "Creating a space requires "
                + "an explicit bootstrap; historical records are not assumed empty.",
            [UiTextKey.DataSpacesBootstrapConfirmLabel] =
                "I understand this will bootstrap the space namespace.",
            [UiTextKey.DataSpacesChooseFolder] = "Choose…",
            [UiTextKey.DataSpacesChooseCreateParentTitle] =
                "Choose the new space's parent folder",
            [UiTextKey.DataSpacesCreateButton] = "Create blank space",
            [UiTextKey.DataSpacesCreateSucceededFormat] =
                "Created {0}. Space ID: {1}. Data root: {2}.",
            [UiTextKey.DataSpacesCreateFailedFormat] =
                "Space creation failed ({0}).",
            [UiTextKey.DataSpacesCreationFactsFormat] =
                "Phase: {0}. Registration: {1}. Initialization: {2}. "
                + "Database writers closed: {3}. Lease released: {4}.",
            [UiTextKey.DataSpacesAppliedIdentityFormat] =
                "Applied space ID: {0}. Data root: {1}.",
            [UiTextKey.DataSpacesKnownOwnedPathsCountFormat] =
                "Known owned paths retained: {0}.",
            [UiTextKey.DataSpacesOpenCreatedSpace] =
                "Open created space",
            [UiTextKey.DataSpacesOperationCancelled] =
                "The operation was cancelled.",
            [UiTextKey.DataSpacesFolderPickFailedFormat] =
                "Folder selection failed ({0}).",
            [UiTextKey.DataSpacesYes] = "Yes",
            [UiTextKey.DataSpacesNo] = "No",
            [UiTextKey.DataSpacesUnknownValue] = "Unknown",
            [UiTextKey.DataProtectionInspectHeading] = "Inspect backup",
            [UiTextKey.DataProtectionInspectDescription] =
                "Choose or enter an existing manifest.json and inspect it "
                + "independently. No restore target or confirmation is "
                + "required, and no restore review or staging is created.",
            [UiTextKey.DataProtectionInspectBackup] = "Inspect backup",
            [UiTextKey.DataProtectionInspectCreatedBackup] =
                "Inspect this backup",
            [UiTextKey
                .DataProtectionInspectCreatedBackupAccessibleNameFormat] =
                "Inspect the backup manifest just published: {0}",
            [UiTextKey.DataProtectionInspectCreatedBackupChanged] =
                "The manifest identity at the created backup path has "
                + "changed. This inspection was not treated as the created "
                + "backup; use Inspect backup to review the current file.",
            [UiTextKey.DataProtectionOpenCreatedBackupFolder] =
                "Open this backup folder",
            [UiTextKey
                .DataProtectionOpenCreatedBackupFolderAccessibleNameFormat] =
                "Open the folder for this created backup: {0}",
            [UiTextKey.DataProtectionOpenCreatedBackupFolderInProgress] =
                "Asking Windows to open this backup folder...",
            [UiTextKey
                .DataProtectionOpenCreatedBackupFolderRequestedFormat] =
                "Windows accepted the request to open this backup folder: "
                + "{0}. This does not confirm that a window was observed.",
            [UiTextKey
                .DataProtectionOpenCreatedBackupFolderUnavailableFormat] =
                "This created backup folder cannot be opened because its "
                + "folder or manifest is unavailable, changed, or could not "
                + "be verified safely. No other location was opened. Inspect "
                + "this backup again or retry this action ({0}).",
            [UiTextKey
                .DataProtectionOpenCreatedBackupFolderRejectedFormat] =
                "This backup folder cannot be opened right now; no other "
                + "location was opened. Retry when the application is "
                + "available ({0}).",
            [UiTextKey
                .DataProtectionOpenCreatedBackupFolderFailedFormat] =
                "The request to open this backup folder did not complete or "
                + "was not accepted by Windows. You can retry ({0}).",
            [UiTextKey.DataProtectionInspectInProgress] =
                "Inspecting the selected backup manifest...",
            [UiTextKey.DataProtectionInspectInputChanged] =
                "The manifest input changed. The previous inspection result "
                + "no longer applies.",
            [UiTextKey.DataProtectionInspectCancelled] =
                "Backup inspection was cancelled.",
            [UiTextKey.DataProtectionInspectUnavailable] =
                "Backup inspection is unavailable while the application is "
                + "closing, migrating, or busy.",
            [UiTextKey.DataProtectionInspectFailedFormat] =
                "Backup inspection failed ({0}).",
            [UiTextKey.DataProtectionInspectIdentityFormat] =
                "Backup {0}; created (UTC) {1}; source {2}; "
                + "inspected manifest {3}; manifest SHA-256 {4}.",
            [UiTextKey.DataProtectionInspectSourceLegacy] =
                "legacy or unassigned source",
            [UiTextKey.DataProtectionInspectSourceAssignedFormat] =
                "space {0}",
            [UiTextKey.DataProtectionInspectSourceUnknown] =
                "unknown source",
            [UiTextKey.DataProtectionInspectCompletenessFormat] =
                "Declared package completeness: {0}",
            [UiTextKey.DataProtectionInspectCompletenessMetadataOnly] =
                "complete persistent metadata; originals not included",
            [UiTextKey.DataProtectionInspectCompletenessMetadataPartial] =
                "partial persistent metadata; originals not included",
            [UiTextKey.DataProtectionInspectCompletenessOriginalsPartial] =
                "partial selected originals",
            [UiTextKey.DataProtectionInspectCompletenessOriginalsComplete] =
                "declared complete selected originals",
            [UiTextKey.DataProtectionInspectCompletenessUnknown] =
                "unknown or unsupported completeness",
            [UiTextKey.DataProtectionInspectOriginalsFormat] =
                "Declared originals: {0}; manifest original issues: {1}.",
            [UiTextKey.DataProtectionInspectOriginalsHeading] =
                "Original members recorded by the manifest",
            [UiTextKey.DataProtectionInspectOriginalsScopeLabel] =
                "Original member range",
            [UiTextKey.DataProtectionInspectOriginalsScopeAll] =
                "All recorded members",
            [UiTextKey.DataProtectionInspectOriginalsScopeOmitted] =
                "Omitted only",
            [UiTextKey.DataProtectionInspectOriginalsScopeAllFormat] =
                "All recorded members: {0} included, {1} omitted.",
            [UiTextKey.DataProtectionInspectOriginalsScopeOmittedFormat] =
                "Omitted originals: {0}.",
            [UiTextKey.DataProtectionInspectOriginalsEmpty] =
                "The inspected manifest records no included or omitted "
                + "original members.",
            [UiTextKey.DataProtectionInspectOriginalsOmittedEmpty] =
                "The inspected manifest records no omitted original members.",
            [UiTextKey.DataProtectionInspectOriginalsPageFormat] =
                "Showing originals {0}–{1} of {2}.",
            [UiTextKey.DataProtectionInspectOriginalsOmittedPageFormat] =
                "Showing omitted originals {0}–{1} of {2}.",
            [UiTextKey.DataProtectionInspectOriginalsPrevious] =
                "Previous originals",
            [UiTextKey.DataProtectionInspectOriginalsNext] =
                "Next originals",
            [UiTextKey.DataProtectionInspectOriginalIncluded] =
                "Included",
            [UiTextKey.DataProtectionInspectOriginalOmitted] =
                "Omitted",
            [UiTextKey.DataProtectionInspectOriginalRootFormat] =
                "Root: {0}",
            [UiTextKey.DataProtectionInspectOriginalPathFormat] =
                "Relative path: {0}",
            [UiTextKey.DataProtectionInspectOriginalIncludedDetailsFormat] =
                "{0:N0} bytes; SHA-256 {1}; version {2}.",
            [UiTextKey.DataProtectionInspectOriginalOmittedDetailsFormat] =
                "Manifest issue code: {0}.",
            [UiTextKey.DataProtectionInspectOriginalVersionUnknown] =
                "unknown",
            [UiTextKey.DataProtectionInspectOriginalAccessibleNameFormat] =
                "{0}. {1}. {2}. {3}",
            [UiTextKey.DataProtectionInspectChecksHeading] =
                "Checks actually performed",
            [UiTextKey.DataProtectionInspectChecksSummaryFormat] =
                "Verified: {0}; not verified: {1}.",
            [UiTextKey.DataProtectionInspectCheckFormat] = "{0}: {1}",
            [UiTextKey.DataProtectionInspectCheckPassed] = "verified",
            [UiTextKey.DataProtectionInspectCheckFailed] = "Check failed",
            [UiTextKey.DataProtectionInspectCheckUnavailable] =
                "storage check unavailable or incomplete",
            [UiTextKey.DataProtectionInspectCheckNoOriginals] =
                "No originals to check",
            [UiTextKey.DataProtectionInspectNotFullRecoverability] =
                "Verified checks or included originals do not guarantee that "
                + "the entire backup is fully recoverable.",
            [UiTextKey.DataProtectionInspectCheckManifestSha256] =
                "Manifest SHA-256",
            [UiTextKey.DataProtectionInspectCheckDatabaseSha256] =
                "Database SHA-256",
            [UiTextKey.DataProtectionInspectCheckDatabaseCatalog] =
                "Database catalog",
            [UiTextKey.DataProtectionInspectCheckIntegrity] =
                "Database integrity",
            [UiTextKey.DataProtectionInspectCheckForeignKey] =
                "Foreign keys",
            [UiTextKey.DataProtectionInspectCheckUiPreferences] =
                "UI preferences storage consistency",
            [UiTextKey.DataProtectionInspectCheckDurableMembers] =
                "Durable members",
            [UiTextKey.DataProtectionInspectCheckOriginals] =
                "Declared originals",
            [UiTextKey.DataProtectionInspectCheckOther] = "Other check",
            [UiTextKey.DataProtectionInspectResultAccessibleNameFormat] =
                "{0}. {1}",
            [UiTextKey.LanguageSystem] = "System language",
            [UiTextKey.LanguageChinese] = "简体中文",
            [UiTextKey.LanguageEnglish] = "English",
            [UiTextKey.AppearanceSystem] = "System",
            [UiTextKey.AppearanceLight] = "Light",
            [UiTextKey.AppearanceDark] = "Dark",
            [UiTextKey.Saved] =
                "Interface settings saved. Language changes apply next launch.",
            [UiTextKey.SessionOnly] =
                "Appearance changes applied for this session, but saving failed. "
                + "Language was not changed; previous settings return next launch.",
            [UiTextKey.MissingFallback] =
                "No interface settings file was found. "
                + "System defaults are in use and will be saved when you choose Save.",
            [UiTextKey.InvalidFallback] =
                "The interface settings file is invalid. "
                + "System defaults are in use and the original file was kept.",
            [UiTextKey.UnreadableFallback] =
                "The interface settings file could not be read. "
                + "System defaults are in use.",
            [UiTextKey.BatchIngestReviewRangeFormat] =
                "Showing {0}–{1} of {2}",
            [UiTextKey.BatchIngestReviewEmpty] =
                "No files selected.",
            [UiTextKey.BatchIngestReviewNoneReady] =
                "No files in this selection are ready to ingest.",
            [UiTextKey.BatchIngestReviewRowFormat] =
                "Row {0} · {1}",
            [UiTextKey.BatchIngestReviewNoName] =
                "Name unavailable",
            [UiTextKey.BatchIngestReviewReady] =
                "Ready to ingest",
            [UiTextKey.BatchIngestReviewProcessing] =
                "Excluded · preprocessing required",
            [UiTextKey.BatchIngestReviewConflict] =
                "Excluded · conflict",
            [UiTextKey.BatchIngestReviewRecovery] =
                "Excluded · recovery blocked",
            [UiTextKey.BatchIngestReviewChanged] =
                "Excluded · changed or unavailable",
            [UiTextKey.BatchIngestReadyCount] = "{0} ready to ingest",
            [UiTextKey.BatchIngestRequiresProcessingCount] =
                "{0} need preprocessing",
            [UiTextKey.BatchIngestConflictCount] = "{0} conflicts",
            [UiTextKey.BatchIngestRecoveryBlockedCount] =
                "{0} recovery blocked",
            [UiTextKey.BatchIngestChangedCount] = "{0} changed or unavailable",
            [UiTextKey.BatchIngestTargetSpaceHeading] =
                "Batch ingest destination space",
            [UiTextKey.BatchIngestTargetSpaceNameLabel] = "Space name",
            [UiTextKey.BatchIngestTargetSpaceIdLabel] = "Full Space ID",
            [UiTextKey.BatchIngestTargetSpaceHelp] =
                "This batch ingest writes only to the space bound to the "
                + "current Host. The preview and Ingest button determine "
                + "the actual submission scope.",
            [UiTextKey.BatchIngestConfirmAvailableHelp] =
                "Batch ingest can be confirmed. Choosing Ingest submits only "
                + "items that appear ready in this preview and remain eligible "
                + "when execution begins.",
            [UiTextKey.BatchIngestConfirmUnavailableHelp] =
                "There are no items ready to ingest, so confirmation is unavailable.",
            [UiTextKey.WindowTitle] = "TraceFold Media Library",
            [UiTextKey.ShellSpaceIdentityShortIdFormat] = "Space {0}",
            [UiTextKey.ShellSpaceIdentityAccessibleNameFormat] =
                "Current space: {0}; Space ID: {1}",
            [UiTextKey.ShellSpaceIdentityIdAccessibleNameFormat] =
                "Space ID: {0}",
            [UiTextKey.ShellSpaceIdentityWindowTitleFormat] =
                "{0} · {2} · {1}",
            [UiTextKey.LibraryMissingRecordsCount] = "Missing files ({0})",
            [UiTextKey.LibraryMissingRecordAccessibleName] =
                "Missing library file {0}; actual file {1}",
            [UiTextKey.LibraryMissingRecordChooseCandidateTitle] =
                "Select one candidate file to compare",
            [UiTextKey.LibraryMissingRecordCandidateChecking] =
                "Comparing the selected file with the stored length and SHA-256...",
            [UiTextKey.LibraryMissingRecordCandidateCancelled] =
                "No candidate file was compared.",
            [UiTextKey.LibraryMissingRecordCandidateMatch] =
                "The selected file matches the stored length and SHA-256 at read time.",
            [UiTextKey.LibraryMissingRecordCandidateMismatch] =
                "The selected file differs from the stored length or SHA-256 at read time.",
            [UiTextKey.LibraryMissingRecordCandidateUnverifiable] =
                "The candidate could not be verified from the matching stored record.",
            [UiTextKey.LibraryMissingRecordCandidateExpectedFormat] =
                "Stored: {0:N0} bytes; SHA-256 {1}",
            [UiTextKey.LibraryMissingRecordCandidateActualFormat] =
                "Selected file at read time: {0:N0} bytes; SHA-256 {1}",
            [UiTextKey.LibraryMissingRecordCandidatePathFormat] =
                "Selected file: {0}",
            [UiTextKey.LibraryMissingRecordCandidateReasonFormat] =
                "Reason: {0}",
            [UiTextKey.LibraryMissingReassociateProposalFormat] =
                "Reassociate the same asset from {0} to the selected matching file {1}. TraceFold changes only the stored path; it does not copy, move, rename, or delete either file.",
            [UiTextKey.LibraryMissingReassociateOutsideRoot] =
                "The selected file is outside this library's root, so this match cannot be used for reassociation.",
            [UiTextKey.LibraryMissingReassociateNestedPath] =
                "The selected file is not a direct child of this library's root, so this match cannot be used for reassociation.",
            [UiTextKey.LibraryMissingReassociateExtensionMismatch] =
                "The selected file has a different extension from the stored file.",
            [UiTextKey.LibraryMissingReassociateUnsupported] =
                "This record or selected file is outside the supported one-file reassociation scope.",
            [UiTextKey.LibraryMissingReassociateWarning] =
                "Only the TraceFold path mapping for this asset will change. Existing metadata, tags, reading progress, bookmarks, audio queue entries, and saved playback positions are retained. Neither physical file will be copied, moved, renamed, or deleted.",
            [UiTextKey.LibraryMissingReassociateTitle] =
                "Reassociate missing file record",
            [UiTextKey.LibraryMissingReassociatePrimary] =
                "Reassociate",
            [UiTextKey.LibraryMissingReassociateDialogName] =
                "Confirm missing-file record reassociation",
            [UiTextKey.LibraryMissingReassociated] =
                "The same asset was reassociated to the selected file; disk files were not changed.",
            [UiTextKey.LibraryMissingReassociatedCleanupUnconfirmed] =
                "The path change was committed, but some retained resources could not be confirmed closed. Refresh to inspect the actual state before another operation.",
            [UiTextKey.LibraryMissingReassociatedRefreshCancelled] =
                "The record was reassociated, but the library refresh was cancelled.",
            [UiTextKey.LibraryMissingReassociatedRefreshFailed] =
                "The record was reassociated, but the library refresh failed.",
            [UiTextKey.LibraryMissingReassociationCancelled] =
                "Missing-record reassociation was cancelled.",
            [UiTextKey.LibraryMissingReassociationFailed] =
                "The missing record could not be reassociated.",
            [UiTextKey.LibraryMissingReassociateRecordMissing] =
                "The record no longer exists. Refresh and try again.",
            [UiTextKey.LibraryMissingReassociateReappeared] =
                "The original file returned or its absence is no longer confirmed. The record was not reassociated.",
            [UiTextKey.LibraryMissingReassociateChanged] =
                "The record changed. Refresh and try again.",
            [UiTextKey.LibraryMissingReassociateRootChanged] =
                "The current library root changed. Refresh and try again.",
            [UiTextKey.LibraryMissingReassociateTargetOccupied] =
                "Another TraceFold record already uses the selected file name.",
            [UiTextKey.LibraryMissingReassociateContentChanged] =
                "The selected file changed or no longer matches the verified content.",
            [UiTextKey.LibraryMissingReassociateActiveOperation] =
                "The asset is in use by another TraceFold operation. Wait for that operation to finish and try again.",
            [UiTextKey.LibraryMissingReassociateOperationConflict] =
                "This reassociation request conflicts with an earlier request. Refresh before trying again.",
            [UiTextKey.LibraryMissingReassociateCommitUnknown] =
                "The reassociation result is not confirmed. Refresh to inspect the actual state before trying again.",
            [UiTextKey.SettingsLoadFailed] =
                "Failed to read settings. Check the local log.",
            [UiTextKey.AutoScanSettingsSaveFailed] =
                "Failed to save the automatic scan setting.",
            [UiTextKey.PageRefreshSettingsSaveFailed] =
                "Failed to save the page refresh setting.",
            [UiTextKey.RefreshIntervalSaveFailed] =
                "Failed to save the refresh interval.",
            [UiTextKey.SettingsNotScanned] = "Not scanned yet",
            [UiTextKey.SettingsNoScanResult] = "No scan result yet.",
            [UiTextKey.SettingsChecking] = "Checking...",
            [UiTextKey.SettingsToolAvailableFormat] =
                "Available: {0}",
            [UiTextKey.SettingsUnknownVersion] = "Unknown version",
            [UiTextKey.SettingsToolUnavailableFormat] =
                "Unavailable: {0}",
            [UiTextKey.SettingsChooseInboxDirectoryTitle] =
                "Select inbox folder",
            [UiTextKey.SettingsChooseLibraryDirectoryTitle] =
                "Select library folder",
            [UiTextKey.SettingsChooseWorkDirectoryTitle] =
                "Select work folder",
            [UiTextKey.SettingsFixDirectories] =
                "Correct the directory settings.",
            [UiTextKey.SettingsSaved] = "Settings saved.",
            [UiTextKey.SettingsDirectoriesSavedStartupPending] =
                "Directories saved, but initialization is not ready. "
                + "Review the startup status.",
            [UiTextKey.SettingsAutoScanName] = "Inbox scanning",
            [UiTextKey.SettingsPageRefreshName] = "Page refresh",
            [UiTextKey.SettingsRefreshIntervalRange] =
                "The refresh interval must be an integer from 5 to 300 seconds.",
            [UiTextKey.SettingsSaveDirectoriesFirst] =
                "Save the three working folders first.",
            [UiTextKey.SettingsRefreshSaved] = "Refresh settings saved.",
            [UiTextKey.SettingsRefreshSaveFailed] =
                "Refresh settings could not be saved.",
            [UiTextKey.SettingsLastScanFormat] = "Last scan: {0}",
            [UiTextKey.SettingsNamedIntervalRangeFormat] =
                "{0} interval must be an integer from 5 to 300 seconds.",
            [UiTextKey.SettingsIntervalFiveSeconds] = "5 seconds",
            [UiTextKey.SettingsIntervalTenSeconds] = "10 seconds",
            [UiTextKey.SettingsIntervalThirtySeconds] = "30 seconds",
            [UiTextKey.SettingsIntervalSixtySeconds] = "60 seconds",
            [UiTextKey.SettingsIntervalCustom] = "Custom",
            [UiTextKey.DiagnosticsNotChecked] = "Not checked",
            [UiTextKey.DiagnosticsChecking] = "Checking",
            [UiTextKey.DiagnosticsRechecking] = "Checking again",
            [UiTextKey.DiagnosticsLastCheckedFormat] = "Last checked: {0}",
            [UiTextKey.DiagnosticsRunFailedFormat] =
                "Diagnostic check failed: {0}",
            [UiTextKey.DiagnosticsCopySucceeded] =
                "Diagnostic summary copied.",
            [UiTextKey.DiagnosticsStatusHealthy] = "Healthy",
            [UiTextKey.DiagnosticsStatusAttention] = "Needs attention",
            [UiTextKey.DiagnosticsStatusUnavailable] = "Unavailable",
            [UiTextKey.DiagnosticsCategoryFolders] = "Folders and storage",
            [UiTextKey.DiagnosticsCategoryDatabase] = "Database",
            [UiTextKey.DiagnosticsCategoryTools] =
                "Preprocessing tools",
            [UiTextKey.DiagnosticsCategoryBackground] =
                "Background status",
            [UiTextKey.DiagnosticsCategoryRuntime] =
                "Logs and runtime",
            [UiTextKey.DiagnosticsAccessibleNameFormat] = "{0}, {1}",
            [UiTextKey.SettingsFieldInbox] = "Inbox folder",
            [UiTextKey.SettingsFieldLibrary] = "Library folder",
            [UiTextKey.SettingsFieldWork] = "Work folder",
            [UiTextKey.SettingsDirectoryRequiredFormat] =
                "{0} must be selected.",
            [UiTextKey.SettingsDirectoryNotAbsoluteFormat] =
                "{0} must use a valid absolute path.",
            [UiTextKey.SettingsDirectoryNotFoundFormat] =
                "{0} does not exist.",
            [UiTextKey.SettingsDirectoryNotWritableFormat] =
                "{0} is not writable.",
            [UiTextKey.SettingsDirectoriesOverlap] =
                "The inbox, library and work directories cannot overlap.",
            [UiTextKey.SettingsValidationFailed] =
                "The settings are invalid.",
            [UiTextKey.SettingsManagedScope] =
                "Managed folders must use this space's fixed inbox, library and work locations.",
            [UiTextKey.SettingsManagedIdentityUnknown] =
                "A managed space folder's physical identity could not be verified.",
            [UiTextKey.SettingsManagedPathsMismatch] =
                "The managed space paths do not match the registered physical location.",
            [UiTextKey.SettingsManagedLeaseMismatch] =
                "The managed space lease does not match its registered physical location.",
            [UiTextKey.ReadOnlyIpcDisabled] =
                "External read-only access is off.",
            [UiTextKey.ReadOnlyIpcEnabledFormat] =
                "External read-only access is on until {0}.",
            [UiTextKey.ReadOnlyIpcUnavailable] =
                "External read-only access is available only in a managed space.",
            [UiTextKey.ReadOnlyIpcClosed] =
                "External read-only access is closed for this Host.",
            [UiTextKey.ReadOnlyIpcBusy] =
                "A previous read-only request is still closing.",
            [UiTextKey.ReadOnlyIpcEnabled] =
                "External read-only access enabled.",
            [UiTextKey.ReadOnlyIpcAlreadyEnabled] =
                "External read-only access is already enabled.",
            [UiTextKey.ReadOnlyIpcRevoked] =
                "External read-only access revoked.",
            [UiTextKey.ReadOnlyIpcCopySucceeded] =
                "Connection information copied.",
            [UiTextKey.ReadOnlyIpcCopyFailed] =
                "Connection information could not be copied.",
            [UiTextKey.ReadOnlyIpcCancelled] =
                "The operation was cancelled.",
            [UiTextKey.ReadOnlyIpcUnknownError] = "Unknown error",
            [UiTextKey.ReadOnlyIpcEnableFailedFormat] =
                "External read-only access could not be enabled ({0}).",
            [UiTextKey.ReadOnlyIpcRevokeFailedFormat] =
                "External read-only access could not be fully revoked ({0}).",
            [UiTextKey.ReadOnlyIpcEndpointFormat] =
                "Local endpoint: {0}",
            [UiTextKey.ReadOnlyIpcExpiresFormat] =
                "Expires: {0}",
            [UiTextKey.InboxCardAccessibleNameFormat] =
                "Inbox file {0}, status {1}",
            [UiTextKey.InboxStatusQueued] = "Queued",
            [UiTextKey.InboxStatusWaitingForStability] =
                "Waiting for file to stabilize",
            [UiTextKey.InboxStatusAnalyzing] = "Analyzing",
            [UiTextKey.InboxStatusReadyToIngest] = "Ready to ingest",
            [UiTextKey.InboxStatusRequiresProcessing] =
                "Requires preprocessing",
            [UiTextKey.InboxStatusIngesting] = "Ingesting",
            [UiTextKey.InboxStatusConflictBlocked] = "Conflict",
            [UiTextKey.InboxStatusCleanupPending] = "Cleanup pending",
            [UiTextKey.InboxStatusCompleted] = "Completed",
            [UiTextKey.InboxStatusRecoveryBlocked] = "Recovery blocked",
            [UiTextKey.InboxStatusUnknown] = "Status unavailable",
            [UiTextKey.InboxProcessingStepCheckSources] =
                "Check source files",
            [UiTextKey.InboxProcessingStepMerge] =
                "Merge audio and video",
            [UiTextKey.InboxProcessingStepVerifyOutput] =
                "Verify output",
            [UiTextKey.InboxProcessingStepWaitingToStart] =
                "Waiting to start",
            [UiTextKey.InboxProcessingStepProcessing] = "Processing",
            [UiTextKey.InboxProcessingStepUnavailable] =
                "Processing step unavailable",
            [UiTextKey.InboxProcessingProgressFormat] = "{0} {1}%",
            [UiTextKey.InboxBatchMediaCountFormat] =
                "Images {0} · Videos {1}",
            [UiTextKey.InboxBatchStateSummaryFormat] =
                "Ready {0} · Requires processing {1} · Conflicts {2} "
                + "· Recovery blocked {3} · Other {4}",
            [UiTextKey.InboxBatchFilterAvailableFormat] =
                "{0} left unfinished in the last batch",
            [UiTextKey.InboxBatchFilterAppliedFormat] =
                "Showing {0} unfinished from the last batch",
            [UiTextKey.InboxBatchFilterEmpty] =
                "No incomplete items from the last batch match the current search and status.",
            [UiTextKey.InboxBatchFilterLoading] =
                "Updating the inbox list…",
            [UiTextKey.InboxBatchFilterSavePending] =
                "Edits are still pending. Save them and try the filter again.",
            [UiTextKey.InboxBatchFilterFailed] =
                "Could not refresh the list. Try again.",
            [UiTextKey.InboxBatchReviewBusy] =
                "Checking the selected files…",
            [UiTextKey.InboxBatchReviewChanged] =
                "The selection or file details changed. Review the batch again.",
            [UiTextKey.InboxBatchReviewFailed] =
                "The batch could not be previewed or confirmed. No items were submitted. Try again.",
            [UiTextKey.InboxBatchNoReady] =
                "No selected files are ready to ingest. Check their status before trying again.",
            [UiTextKey.InboxBatchResultUnknown] =
                "The batch result could not be confirmed. Refresh the inbox and check the files before trying again.",
            [UiTextKey.InboxBatchRefreshFailed] =
                "Failed to refresh the list. Refresh the inbox to check the current files.",
            [UiTextKey.InboxBatchStopRequested] =
                "Stopping after the current file finishes…",
            [UiTextKey.InboxBatchStopped] =
                "The remaining files were not started.",
            [UiTextKey.InboxScanRunning] =
                "Scanning the inbox…",
            [UiTextKey.InboxListReading] =
                "Reading the inbox list…",
            [UiTextKey.InboxListReadFailed] =
                "The inbox list or file details could not be refreshed. Retry to read them again without scanning.",
            [UiTextKey.InboxFilterReading] =
                "Applying filters…",
            [UiTextKey.InboxFilterSaveFailed] =
                "Edits could not be saved. Retry the filter to save them before updating the list.",
            [UiTextKey.InboxFilterReadFailed] =
                "Filters could not be applied. Previous rows are unavailable until the list is refreshed.",
            [UiTextKey.InboxFilterNoMatches] =
                "No inbox files match these filters.",
            [UiTextKey.InboxFilterMatchesFormat] =
                "Matching files: {0}",
            [UiTextKey.InboxNoFiles] =
                "The inbox is empty. Add files to the inbox folder, then select Refresh now.",
            [UiTextKey.InboxReadingSelection] =
                "Reading the selected files…",
            [UiTextKey.InboxDetailsReadFailed] =
                "Failed to load details. Reload the list to try again.",
            [UiTextKey.InboxMissingReviewFormat] =
                "Remove the missing record and draft metadata for “{0}” in row {1}? This cannot be undone. Files on disk will not be deleted.",
            [UiTextKey.InboxMissingReviewSpaceHeading] =
                "Space for this missing-record clear",
            [UiTextKey.InboxMissingReviewSpaceNameLabel] = "Space name",
            [UiTextKey.InboxMissingReviewSpaceIdLabel] = "Full Space ID",
            [UiTextKey.InboxMissingReviewSpaceHelp] =
                "This clear removes only this missing inbox record and draft metadata from the space bound to the current Host. Files on disk are not deleted.",
            [UiTextKey.InboxMissingSaving] =
                "Metadata edits are still pending. Finish saving them before reviewing the record.",
            [UiTextKey.InboxMissingChanged] =
                "The record changed. Nothing was cleared. Reload the list and review the record again.",
            [UiTextKey.InboxMissingAlreadyAbsent] =
                "The record is already absent. Nothing was cleared.",
            [UiTextKey.InboxMissingHistory] =
                "The record has ingest, processing or conflict history and has been kept.",
            [UiTextKey.InboxMissingUnavailable] =
                "The record could not be cleared. Reload the list and review it again.",
            [UiTextKey.InboxMissingClearing] =
                "Clearing the reviewed record…",
            [UiTextKey.InboxMissingUnknown] =
                "Could not confirm the result. Reload the list before trying again.",
            [UiTextKey.InboxMissingCancelled] =
                "Cancelled. The record was not cleared.",
            [UiTextKey.InboxBatchPreparing] =
                "Preparing to start batch ingest.",
            [UiTextKey.InboxBatchProcessingItemFormat] =
                "Processing {0}/{1}: {2}",
            [UiTextKey.InboxFilterAll] = "All states",
            [UiTextKey.InboxFilterReady] = "Ready to ingest",
            [UiTextKey.InboxFilterRequiresProcessing] =
                "Requires processing",
            [UiTextKey.InboxFilterConflict] = "Has conflicts",
            [UiTextKey.InboxStatusProcessing] = "Processing",
            [UiTextKey.InboxStatusInterrupted] = "Interrupted",
            [UiTextKey.InboxStatusSourceMissing] = "Source file missing",
            [UiTextKey.InboxStatusFailed] = "Processing failed",
            [UiTextKey.InboxLoadDetailsFailedFormat] =
                "Failed to load details: {0}",
            [UiTextKey.InboxSelectionChanged] =
                "The selection changed. Refresh and select again.",
            [UiTextKey.InboxBatchMetadataUpdatedFormat] =
                "Updated details for {0} items; {1} were unchanged.",
            [UiTextKey.InboxBatchProcessingSummaryFormat] =
                "Queued {0}; already queued {1}; no processing required {2}; needs attention {3}.",
            [UiTextKey.InboxBatchIngestSummaryFormat] =
                "Ingested {0}; incomplete {1}.",
            [UiTextKey.InboxListRefreshFailedFormat] =
                "Failed to refresh the list: {0}",
            [UiTextKey.InboxPageNoChangeFormat] =
                "{0} Page content did not change.",
            [UiTextKey.InboxScanCompletedFormat] =
                "Scan completed: {0} files observed, {1} created, {2} updated.",
            [UiTextKey.InboxScanNoChangeFormat] =
                "Inbox check completed; page content did not change: "
                + "{0} files observed, {1} created, {2} updated.",
            [UiTextKey.InboxScanNotConfigured] =
                "Inbox scanning is not configured. "
                + "Choose the inbox and work folders in Settings.",
            [UiTextKey.InboxScanInvalidConfiguration] =
                "The inbox scan settings are invalid. "
                + "Review the folder settings.",
            [UiTextKey.InboxScanFailed] =
                "The inbox scan did not complete. "
                + "Review system diagnostics or the logs.",
            [UiTextKey.InboxMissingCleared] = "Missing record cleared.",
            [UiTextKey.InboxRecoveryCheckCompleted] =
                "Recovery check completed.",
            [UiTextKey.InboxRecoveryRetryUnsafe] =
                "This item cannot be retried safely.",
            [UiTextKey.InboxCleanupRetryCompleted] =
                "Cleanup retry completed.",
            [UiTextKey.InboxCleanupRetryStillPending] =
                "Cleanup is still pending. Check whether the source file is in use, then retry.",
            [UiTextKey.InboxCleanupRetrySourceChanged] =
                "The source file changed and was not deleted. Review the inbox item.",
            [UiTextKey.InboxCleanupRetryUnknown] =
                "The cleanup result could not be confirmed. Reload the inbox and check this item.",
            [UiTextKey.InboxCleanupRetryRefreshFailedFormat] =
                "Cleanup retry result: {0} The inbox list could not be refreshed: {1}",
            [UiTextKey.InboxRecoveryLocationOpened] =
                "Opened the file location.",
            [UiTextKey.InboxRecoveryLocationUnavailable] =
                "No recovery file location can be opened safely.",
            [UiTextKey.InboxAutomaticRefreshFailedFormat] =
                "Automatic inbox check failed: {0}",
            [UiTextKey.InboxItemMissing] =
                "This inbox item no longer exists.",
            [UiTextKey.InboxAutomaticScanFailed] =
                "Automatic scan failed. Review system diagnostics or the logs.",
            [UiTextKey.InboxConflictChanged] =
                "The conflict record changed. Refresh and try again.",
            [UiTextKey.InboxProcessingQueued] = "Added to the processing queue.",
            [UiTextKey.InboxProcessingAlreadyActive] =
                "This file is already being processed.",
            [UiTextKey.InboxProcessingCancelled] = "Queued processing cancelled.",
            [UiTextKey.InboxProcessingStopping] = "Stopping processing.",
            [UiTextKey.InboxProcessingNotEligible] =
                "This file is not eligible for preprocessing. "
                + "Review its state and source file, then try again.",
            [UiTextKey.InboxProcessingToolUnavailable] =
                "The preprocessing tool is unavailable.",
            [UiTextKey.InboxProcessingSourceMissing] =
                "The source file no longer exists.",
            [UiTextKey.InboxProcessingSourceChanged] =
                "The source file changed. Refresh again.",
            [UiTextKey.InboxProcessingShuttingDown] =
                "TraceFold is shutting down.",
            [UiTextKey.InboxProcessingFailed] =
                "Preprocessing did not complete. "
                + "Review the item status and diagnostics before retrying.",
            [UiTextKey.InboxProcessingIncomplete] =
                "The preprocessing operation did not complete.",
            [UiTextKey.InboxProcessingRestoreReconfirmationRequired] =
                "This item came from a restored backup. "
                + "Confirm its source file and previous processing intent "
                + "before starting preprocessing again.",
            [UiTextKey.InboxIngestCompleted] = "Ingest completed.",
            [UiTextKey.InboxIngestConflictBlocked] =
                "A conflict was detected and the source file was kept.",
            [UiTextKey.InboxIngestSkipped] =
                "This conflict was skipped and the source file was kept.",
            [UiTextKey.InboxIngestConflictChanged] =
                "The conflict contents changed. Confirm them again.",
            [UiTextKey.InboxIngestRequiresProcessing] =
                "Preprocessing must be completed first.",
            [UiTextKey.InboxIngestSourceMissing] =
                "The source file no longer exists.",
            [UiTextKey.InboxIngestSourceChanged] =
                "The source file changed. Refresh again.",
            [UiTextKey.InboxIngestCleanupPending] =
                "The library file was saved; source cleanup should be retried.",
            [UiTextKey.InboxIngestShuttingDown] =
                "TraceFold is shutting down; no new ingest was started.",
            [UiTextKey.InboxIngestIncomplete] =
                "Ingest did not complete. Check the item status.",
            [UiTextKey.InboxInspectorWaitingToStart] =
                "Waiting to start",
            [UiTextKey.InboxInspectorRecoveryBlocked] =
                "Automatic recovery is unavailable. Run the recovery check again.",
            [UiTextKey.InboxInspectorCleanupScheduled] =
                "Ingest completed; cleanup will be retried automatically.",
            [UiTextKey.InboxInspectorCleanupManual] =
                "Ingest completed; source cleanup must be retried manually.",
            [UiTextKey.InboxInspectorStateRequiresProcessing] =
                "This file must complete preprocessing first.",
            [UiTextKey.InboxInspectorStateQueued] =
                "Preprocessing is queued and the source file will remain unchanged.",
            [UiTextKey.InboxInspectorStateProcessing] =
                "A verifiable ingest file is being prepared.",
            [UiTextKey.InboxInspectorStateInterrupted] =
                "Preprocessing was interrupted. Confirm the source file before retrying.",
            [UiTextKey.InboxInspectorStateConflict] =
                "The same name or duplicate content was detected; the source file was kept.",
            [UiTextKey.InboxInspectorStateSourceMissing] =
                "The source file no longer exists. This stale record can be cleared.",
            [UiTextKey.InboxInspectorStateFailed] =
                "Processing failed and the source file was kept. Confirm it before retrying.",
            [UiTextKey.InboxInspectorStateCleanupPending] =
                "The library file was saved, but source cleanup is not complete.",
            [UiTextKey.InboxInspectorStateRecoveryBlocked] =
                "Recovery evidence is ambiguous; the files remain unchanged.",
            [UiTextKey.MetadataEditorMissingDocument] =
                "No editable media record was found.",
            [UiTextKey.MetadataEditorVersionConflict] =
                "The media record changed elsewhere. Review the latest details.",
            [UiTextKey.MetadataEditorSaveFailed] =
                "The media record could not be saved. Try again.",
            [UiTextKey.LibraryMediaKindImage] = "Image",
            [UiTextKey.LibraryMediaKindVideo] = "Video",
            [UiTextKey.LibraryMediaKindComic] = "Comic",
            [UiTextKey.LibraryMediaKindEBook] = "E-book",
            [UiTextKey.LibraryMediaKindUnknown] = "Unknown type",
            [UiTextKey.LibraryAvailabilityAvailable] = "Available",
            [UiTextKey.LibraryAvailabilityConfirmedMissing] =
                "File missing",
            [UiTextKey.LibraryAvailabilityRootMissing] =
                "Library directory unavailable",
            [UiTextKey.LibraryAvailabilityVolumeNotReady] =
                "Disk not ready",
            [UiTextKey.LibraryAvailabilityAccessDenied] =
                "Access denied",
            [UiTextKey.LibraryAvailabilityIoUnavailable] =
                "Temporarily unavailable",
            [UiTextKey.LibraryAvailabilityInvalidPath] =
                "Registered path invalid",
            [UiTextKey.LibraryAvailabilityUnknown] = "Unknown status",
            [UiTextKey.LibraryLifecycleActive] = "Active",
            [UiTextKey.LibraryLifecycleArchived] = "Archived",
            [UiTextKey.LibraryLifecycleRemoved] = "Removed",
            [UiTextKey.LibraryLifecycleUnknown] =
                "Lifecycle state unknown",
            [UiTextKey.LibraryLifecycleHistoryShow] =
                "View lifecycle operations",
            [UiTextKey.LibraryLifecycleHistoryHide] =
                "Hide lifecycle operations",
            [UiTextKey.LibraryLifecycleHistoryHeading] =
                "Committed lifecycle operations",
            [UiTextKey.LibraryLifecycleHistoryHelp] =
                "Committed archive, remove and restore operations for this "
                + "asset, read newest first in bounded pages. Operator "
                + "identity is not recorded.",
            [UiTextKey.LibraryLifecycleHistoryEmpty] =
                "No committed lifecycle operations.",
            [UiTextKey.LibraryLifecycleHistoryLoading] =
                "Reading committed lifecycle operations...",
            [UiTextKey.LibraryLifecycleHistoryUnavailable] =
                "Lifecycle history is unavailable for this host.",
            [UiTextKey.LibraryLifecycleHistoryFailed] =
                "Committed lifecycle operations could not be read.",
            [UiTextKey.LibraryLifecycleHistoryHasMore] =
                "Older committed lifecycle operations are available.",
            [UiTextKey.LibraryLifecycleHistoryLoadMore] =
                "Load older lifecycle operations",
            [UiTextKey.LibraryLifecycleHistoryLoadMoreFailed] =
                "Older committed lifecycle operations could not be read.",
            [UiTextKey.LibraryLifecycleHistoryInvalidFormat] =
                "{0} historical operation receipt(s) could not be decoded.",
            [UiTextKey.LibraryLifecycleHistoryTransitionFormat] =
                "{0} · {1} → {2} · lifecycle version {3} · {4}",
            [UiTextKey.LibraryLifecycleHistoryOperationIdFormat] =
                "Operation ID: {0}",
            [UiTextKey.LibraryLifecycleHistoryAccessibleFormat] =
                "Committed library lifecycle operation. {0}. {1}",
            [UiTextKey.LibraryCardAccessibleNameFormat] =
                "Library file {0}, actual file {1}, {2}",
            [UiTextKey.LibraryCardAccessibleWarningFormat] =
                "; access status {0}",
            [UiTextKey.LibraryFilterMediaFormat] = "Media: {0}",
            [UiTextKey.LibraryFilterAuthorFormat] = "Author: {0}",
            [UiTextKey.LibraryFilterSeriesFormat] = "Series: {0}",
            [UiTextKey.LibraryFilterTagFormat] = "Tag: {0}",
            [UiTextKey.LibraryFilterLifecycleFormat] =
                "Lifecycle: {0}",
            [UiTextKey.LibraryFilterMissingAuthors] = "Missing author",
            [UiTextKey.LibraryFilterMissingSeries] = "Missing series",
            [UiTextKey.LibraryFilterMissingTags] = "Missing tag",
            [UiTextKey.LibraryFilterDisplayNameCustomized] =
                "Display name: customized",
            [UiTextKey.LibraryFilterDisplayNameActual] =
                "Display name: actual filename",
            [UiTextKey.LibraryFilterReadingProgressInProgress] =
                "Reading progress: in progress",
            [UiTextKey.LibraryFilterReadingProgressHasSavedPosition] =
                "Reading progress: has resume position",
            [UiTextKey.LibraryFilterFavoritesOnly] =
                "Favorites only",
            [UiTextKey.LibraryFilterSearchScopeMusicTags] =
                "Search scope: names and music tags",
            [UiTextKey.LibraryFavoriteAdd] = "Add to favorites",
            [UiTextKey.LibraryFavoriteRemove] =
                "Remove from favorites",
            [UiTextKey.LibraryFavoriteUnavailable] =
                "The favorite service is unavailable.",
            [UiTextKey.LibraryFavoriteUnavailableAction] =
                "Favorite unavailable",
            [UiTextKey.LibraryFavoriteAdded] =
                "Added to favorites.",
            [UiTextKey.LibraryFavoriteRemoved] =
                "Removed from favorites.",
            [UiTextKey.LibraryFavoriteUnchanged] =
                "The favorite state did not change.",
            [UiTextKey.LibraryFavoriteVersionConflict] =
                "The favorite state changed. Refresh and try again.",
            [UiTextKey.LibraryFavoriteLifecycleConflict] =
                "The item lifecycle changed. Refresh and try again.",
            [UiTextKey.LibraryFavoriteNotFound] =
                "The library item no longer exists.",
            [UiTextKey.LibraryFavoriteRefreshIncomplete] =
                "The favorite state was saved, but the library refresh "
                + "did not complete.",
            [UiTextKey.LibraryFavoriteCommitOutcomeUnknown] =
                "Could not confirm whether the favorite operation "
                + "was committed. "
                + "Refresh and verify before trying again.",
            [UiTextKey.LibraryFavoriteFailed] =
                "The favorite operation failed.",
            [UiTextKey.LibraryRefreshCompleted] = "Library refreshed.",
            [UiTextKey.LibraryPageNoChange] =
                "Library content did not change.",
            [UiTextKey.LibraryRefreshFailedFormat] =
                "Failed to refresh the library: {0}",
            [UiTextKey.LibrarySortSaveFailedFormat] =
                "Failed to save the sort setting: {0}",
            [UiTextKey.LibraryAssetMissing] =
                "This library asset no longer exists.",
            [UiTextKey.LibraryAssetRevealUnavailable] =
                "The library file is no longer at its registered location.",
            [UiTextKey.LibraryLifecycleBindingUnknown] =
                "This item does not have a verified lifecycle state and "
                + "version, so no content was opened.",
            [UiTextKey.LibraryLifecycleBindingChanged] =
                "This item changed. Refresh the list before trying again.",
            [UiTextKey.LibraryMetadataOnlyReadOnly] =
                "Archived and removed items show metadata only. Preview, "
                + "playback, editing, and opening the containing folder are "
                + "disabled.",
            [UiTextKey.LibraryStoredSha256Heading] =
                "Recorded library SHA-256",
            [UiTextKey.LibraryStoredSha256Description] =
                "SHA-256 recorded when this library item was ingested. "
                + "This view does not read or rehash the file. For directory "
                + "assets, the digest may describe the ingested archive or "
                + "directory content rather than an individual file's "
                + "current hash.",
            [UiTextKey.LibraryStoredSha256ValueAutomationName] =
                "Recorded library SHA-256 value",
            [UiTextKey.LibraryLifecycleAssetIdentityFormat] = "{0}\n{1}\nAsset ID: {2:D}",
            [UiTextKey.LibraryArchiveDialogTitle] = "Archive item",
            [UiTextKey.LibraryArchiveDialogWarning] =
                "Archiving removes the item from the Active list. The disk "
                + "file, metadata and path reservation are kept, and the item "
                + "can be restored later.",
            [UiTextKey.LibraryArchiveDialogPrimary] = "Archive",
            [UiTextKey.LibraryRemoveDialogTitle] =
                "Remove item from the library",
            [UiTextKey.LibraryRemoveDialogWarning] =
                "This is a logical library removal. It does not delete the "
                + "disk file and keeps the metadata and path reservation. "
                + "The item can be restored later.",
            [UiTextKey.LibraryRemoveDialogPrimary] =
                "Remove from library",
            [UiTextKey.LibraryRestoreDialogTitle] = "Restore item",
            [UiTextKey.LibraryRestoreDialogWarning] =
                "Restoring returns the item to the Active library without "
                + "changing the disk file or existing metadata.",
            [UiTextKey.LibraryRestoreDialogPrimary] = "Restore",
            [UiTextKey.LibraryLifecycleActionCancelledFormat] =
                "{0} was cancelled.",
            [UiTextKey.LibraryLifecycleActionBlockedFormat] =
                "{0} was not committed ({1}).",
            [UiTextKey.LibraryLifecycleActionFailedFormat] =
                "{0} failed ({1}).",
            [UiTextKey.LibraryLifecycleActionFailed] = "{0} failed.",
            [UiTextKey.LibraryLifecycleActionCommittedFormat] =
                "{0} completed.",
            [UiTextKey.LibraryLifecycleActionCommittedWithWarningFormat] =
                "{0} completed, but cleanup reported {1}.",
            [UiTextKey.LibraryLifecycleActionCommittedRefreshCancelledFormat] =
                "{0} completed, but the list refresh was cancelled.",
            [UiTextKey.LibraryLifecycleActionCommittedRefreshFailedFormat] =
                "{0} completed, but the list refresh failed.",
            [UiTextKey.LibraryLifecycleActionCommittedRefreshCancelledWithWarningsFormat] =
                "{0} completed, but the list refresh was cancelled. "
                + "Warnings: {1}.",
            [UiTextKey.LibraryLifecycleActionCommittedRefreshFailedWithWarningsFormat] =
                "{0} completed, but the list refresh failed. "
                + "Warnings: {1}.",
            [UiTextKey.LibraryRestoreSelected] = "Restore",
            [UiTextKey.LibraryRestoreCancelled] = "Restore was cancelled.",
            [UiTextKey.LibraryRestoreCommitted] =
                "The item was restored to Active.",
            [UiTextKey.LibraryRestoreCommittedWithWarningFormat] =
                "The item was restored to Active, but cleanup reported {0}.",
            [UiTextKey.LibraryRestoreCommittedRefreshCancelled] =
                "The item was restored to Active, but the list refresh was "
                + "cancelled.",
            [UiTextKey.LibraryRestoreCommittedRefreshFailed] =
                "The item was restored to Active, but the list refresh "
                + "failed.",
            [UiTextKey.LibraryRestoreBlockedFormat] =
                "Restore was not committed ({0}).",
            [UiTextKey.LibraryRestoreFailedFormat] =
                "Restore failed ({0}).",
            [UiTextKey.LibraryRestoreFailed] = "Restore failed.",
            [UiTextKey.LibraryMissingRemoved] =
                "The missing record was removed; disk files were not deleted.",
            [UiTextKey.LibraryMissingRemovedRefreshCancelled] =
                "The missing record was removed, but the refresh was cancelled.",
            [UiTextKey.LibraryMissingRemovalCancelled] =
                "Missing-record removal was cancelled.",
            [UiTextKey.LibraryMissingRemovedRefreshFailed] =
                "The missing record was removed, but the refresh failed.",
            [UiTextKey.LibraryMissingRemovalFailed] =
                "The missing record could not be removed.",
            [UiTextKey.LibraryBatchUpdatedFormat] =
                "Updated {0} library files.",
            [UiTextKey.LibraryBatchCancelled] =
                "Batch editing was cancelled and the current selection was kept.",
            [UiTextKey.LibraryBatchOpenFailed] =
                "Batch editing could not be opened or submitted; "
                + "the current selection was kept.",
            [UiTextKey.LibraryBatchUndoCompletedFormat] =
                "The previous batch was undone; {0} items were restored.",
            [UiTextKey.LibraryBatchUndoCancelled] = "Undo was cancelled.",
            [UiTextKey.LibraryBatchUndoFailed] =
                "The previous batch could not be undone.",
            [UiTextKey.LibraryAutomaticRefreshFailedFormat] =
                "Automatic library check failed: {0}",
            [UiTextKey.LibraryDetailsLoadFailedFormat] =
                "Failed to load asset details: {0}",
            [UiTextKey.LibraryQueryChangedSelectionCleared] =
                "The query changed, so the selection was cleared.",
            [UiTextKey.LibraryEmptyResultsDefault] =
                "There are no active files in this library.",
            [UiTextKey.LibraryEmptyResultsFiltered] =
                "No library files match the current search or filters.",
            [UiTextKey.LibraryLoadMoreStale] =
                "The lifecycle list changed. Refresh or apply the filter again.",
            [UiTextKey.LibraryLoadMoreFailedFormat] =
                "Failed to load more library records: {0}",
            [UiTextKey.LibraryBatchErrorVersionConflict] =
                "The selected records changed. Refresh and try again.",
            [UiTextKey.LibraryBatchErrorSelectionMissing] =
                "A selected record no longer exists. Refresh and try again.",
            [UiTextKey.LibraryBatchErrorIncomplete] =
                "Batch editing did not complete; the current selection was kept.",
            [UiTextKey.LibraryMissingErrorRecordMissing] =
                "The record no longer exists. Refresh and try again.",
            [UiTextKey.LibraryMissingErrorReappeared] =
                "The file returned or its absence is no longer confirmed; "
                + "the record was not removed.",
            [UiTextKey.LibraryMissingErrorChanged] =
                "The record changed. Refresh and try again.",
            [UiTextKey.LibraryMissingErrorRootChanged] =
                "The library directory changed. Refresh and try again.",
            [UiTextKey.LibraryMissingErrorPathChanged] =
                "The record path changed. Refresh and try again.",
            [UiTextKey.LibraryMissingErrorBound] =
                "The record still has related operations and cannot be removed safely.",
            [UiTextKey.LibraryMissingErrorPersistence] =
                "The library database could not be written; "
                + "the record was not removed.",
            [UiTextKey.LibraryMissingErrorUnknown] =
                "The missing record could not be removed. Refresh and try again.",
            [UiTextKey.LibraryMissingErrorCommitOutcomeUnknown] =
                "The removal result is not confirmed. Refresh to check the "
                + "actual state before trying again; do not assume whether the "
                + "record still exists.",
            [UiTextKey.LibraryUndoErrorVersionConflict] =
                "The records changed after the batch, so it cannot be undone.",
            [UiTextKey.LibraryUndoErrorUnavailable] =
                "There is no batch edit available to undo.",
            [UiTextKey.LibraryUndoErrorUnknown] =
                "The previous batch could not be undone.",
            [UiTextKey.LibraryImportComicFolder] =
                "Import comic folder",
            [UiTextKey.LibraryImportComicFolderPickerTitle] =
                "Select a comic image folder",
            [UiTextKey.LibraryImportComicFolderReviewFormat] =
                "Source: {0}; page count {1}; source kind {2}; {3:N0} source bytes; SHA-256 {4}.",
            [UiTextKey.LibraryImportComicFolderTargetFormat] =
                "Target name: {0}. {1}",
            [UiTextKey.LibraryImportComicFolderTargetAvailable] =
                "The target is available. The source folder will be retained.",
            [UiTextKey.LibraryImportComicFolderTargetConflict] =
                "The target name already exists.",
            [UiTextKey.LibraryImportComicFolderTargetLabel] =
                "Target folder name",
            [UiTextKey.LibraryImportComicFolderTargetRevalidate] =
                "The target name and availability will be checked again during import.",
            [UiTextKey.LibraryImportComicFolderConfirm] =
                "Confirm import",
            [UiTextKey.LibraryImportComicFolderCancel] = "Cancel",
            [UiTextKey.LibraryImportComicFolderCancelled] =
                "Comic folder import was cancelled.",
            [UiTextKey.LibraryImportComicFolderIdle] =
                "Ready to import one comic folder.",
            [UiTextKey.LibraryImportComicFolderScanActive] =
                "An Inbox scan is active. Wait for it to finish.",
            [UiTextKey.LibraryImportComicFolderScanPending] =
                "An Inbox scan is queued. Comic folder import is unavailable until it finishes.",
            [UiTextKey.LibraryImportComicFolderBusy] =
                "A comic folder import is active.",
            [UiTextKey.LibraryImportComicFolderQueued] =
                "A comic folder import is queued.",
            [UiTextKey.LibraryImportComicFolderCompleted] =
                "The comic folder was imported as one volume.",
            [UiTextKey.LibraryImportComicFolderCleanupPending] =
                "The comic folder was imported, but cleanup is pending.",
            [UiTextKey.LibraryImportComicFolderConflict] =
                "The target name conflicted with an existing item.",
            [UiTextKey.LibraryImportComicFolderPreviewExpired] =
                "The import preview expired. Select the folder again.",
            [UiTextKey.LibraryImportComicFolderSourceChanged] =
                "The source folder changed after preview. Select it again.",
            [UiTextKey.LibraryImportComicFolderNotReady] =
                "The space is not ready for comic folder import.",
            [UiTextKey.LibraryImportComicFolderShuttingDown] =
                "The application is shutting down.",
            [UiTextKey.LibraryImportComicFolderFailed] =
                "The comic folder could not be imported.",
            [UiTextKey.LibraryImportComicFolderErrorFormat] =
                "{0} ({1})",
            [UiTextKey.LibraryImportComicFolderIdentityFormat] =
                "Operation {0}; asset {1}; target {2}.",
            [UiTextKey.LibraryImportComicFolderNotAssigned] =
                "not assigned",
            [UiTextKey.LibraryImportComicFolderRefreshFailedFormat] =
                "{0} The library refresh failed ({1}).",
            [UiTextKey.LibraryImportComicFolderSourceKindDirectory] =
                "image folder",
            [UiTextKey.LibraryImportComicFolderSourceKindCbz] =
                "CBZ archive",
            [UiTextKey.LibraryImportComicFolderSourceKindUnknown] =
                "unknown source",
            [UiTextKey.ComicReaderAcceptMapping] = "Accept mapping",
            [UiTextKey.ComicReaderMappingPreviousPageFormat] =
                "Previous page: {0} · source order {1} · "
                + "reading page {2}",
            [UiTextKey.ComicReaderMappingPreviousPageUnknownFormat] =
                "Previous page manifest unavailable · ID: {0}",
            [UiTextKey.ComicReaderMappingPreviousPageIdFormat] =
                "Previous page ID: {0}",
            [UiTextKey.ComicReaderMappingCandidateFormat] =
                "Current page: {0} · source order {1} · "
                + "reading page {2} · {3} · {4}% · ID: {5}",
            [UiTextKey.ComicReaderMappingCandidateUnknownFormat] =
                "Current page manifest unavailable · {0} · "
                + "{1}% · ID: {2}",
            [UiTextKey.ComicReaderBookmarkPositionRestoreFailed] =
                "The bookmark page is shown, but its in-page position could not be restored.",
            [UiTextKey.ComicReaderBookmarkDeleted] =
                "Comic bookmark removed.",
            [UiTextKey.ComicReaderBookmarkDeleteTitle] =
                "Delete comic bookmark?",
            [UiTextKey.ComicReaderBookmarkDeleteConfirmationFormat] =
                "Delete \"{0}\" at page {1}/{2} in \"{3}\"?",
            [UiTextKey.ComicReaderBookmarkDeleteConfirm] =
                "Delete bookmark",
            [UiTextKey.ComicReaderBookmarkDeleteDialogName] =
                "Comic bookmark delete confirmation",
            [UiTextKey.ComicReaderBookmarkDeleteUnavailable] =
                "The selected bookmark or reading session changed. Nothing was deleted.",
            [UiTextKey.ComicReaderUnknownVolumeName] =
                "Current comic",
            [UiTextKey.ComicReaderBookmarkRenamed] =
                "Comic bookmark renamed. Its page and reading progress were not changed.",
            [UiTextKey.ComicReaderBookmarkLabelPlaceholder] =
                "Bookmark label (optional)",
            [UiTextKey.ComicReaderBookmarkLabelTooLong] =
                "Bookmark labels must be 256 characters or fewer.",
            [UiTextKey.ComicReaderBookmarkReopenRequired] =
                "The page order changed. Reopen the reading window and try again.",
            [UiTextKey.ComicReaderBookmarkPositionNotReady] =
                "The current page position is not settled. Wait for the page "
                + "to settle, then try again.",
            [UiTextKey.ComicReaderBookmarkSaved] = "Comic bookmark saved.",
            [UiTextKey.ComicReaderBookmarksHeading] = "Bookmarks",
            [UiTextKey.ComicReaderBookmarkFilterPlaceholder] =
                "Filter bookmarks by name",
            [UiTextKey.ComicReaderClearBookmarkFilter] =
                "Clear bookmark filter",
            [UiTextKey.ComicReaderNoMatchingBookmarks] =
                "No bookmarks match this name filter.",
            [UiTextKey.ComicReaderBookmarkPagePositionFormat] =
                "Page {0} of {1}",
            [UiTextKey.ComicReaderBookmarkPagePositionUnknown] =
                "Page position unavailable",
            [UiTextKey.ComicReaderBookmarkPageOffsetTop] =
                "Top of page",
            [UiTextKey.ComicReaderBookmarkPageOffsetApproxFormat] =
                "About {0}% into page",
            [UiTextKey.ComicReaderBookmarkPageOffsetUnknown] =
                "In-page position unavailable",
            [UiTextKey.ComicReaderBookmarkAccessibleNameFormat] =
                "{0}, {1}, {2}",
            [
                UiTextKey
                    .ComicReaderBookmarkAccessibleNameWithoutPageOffsetFormat
            ] = "{0}, {1}",
            [UiTextKey.ComicReaderConfirmWeakMappings] =
                "Confirm weak or name-only mappings",
            [UiTextKey.ComicReaderCustomOrderApplied] =
                "Custom comic page order saved.",
            [UiTextKey.ComicReaderOrderUnchanged] =
                "The comic page order is unchanged.",
            [UiTextKey.ComicReaderDefaultBookmarkLabel] = "Bookmark",
            [UiTextKey.ComicReaderDeleteBookmark] = "Delete bookmark",
            [UiTextKey.ComicReaderRenameBookmark] = "Rename bookmark",
            [UiTextKey.ComicReaderRenameBookmarkLabelPlaceholder] =
                "New bookmark name",
            [UiTextKey.ComicReaderDragDropHint] =
                "Drag selected pages onto a target page. "
                + "Drop above or below the target to place the block before or after it. "
                + "Keyboard: Ctrl+A selects all; Alt+Up/Down moves one slot; "
                + "Ctrl+Shift+R reverses the selected pages; Enter opens the primary selected page.",
            [UiTextKey.ComicReaderErrorFormat] =
                "Comic operation failed ({0}).",
            [UiTextKey.ComicReaderGoToBookmark] = "Go to bookmark",
            [UiTextKey.ComicReaderPreviousBookmark] =
                "Previous bookmark",
            [UiTextKey.ComicReaderNextBookmark] = "Next bookmark",
            [UiTextKey.ComicReaderBookmarkNavigationHelp] =
                "Navigate only the bookmarks currently shown by the filter. "
                + "Selecting a row does not jump until you use a jump command.",
            [UiTextKey.ComicReaderBookmarkSelectionPositionFormat] =
                "Selected bookmark: {0} ({1} of {2} in the current "
                + "filtered list)",
            [UiTextKey.ComicReaderBookmarkDraftBlocksNavigation] =
                "Finish, submit, or restore the saved bookmark name before "
                + "jumping to another bookmark.",
            [UiTextKey.ComicReaderBookmarkUnavailableNavigation] =
                "The selected bookmark has no usable page position, so "
                + "previous and next bookmark navigation are unavailable.",
            [UiTextKey.ComicReaderGoToPage] = "Go to page",
            [UiTextKey.ComicReaderMappingIncomplete] =
                "Map every previous page before applying the previous order.",
            [UiTextKey.ComicReaderLoadMoreMappings] =
                "Load more mapping candidates",
            [UiTextKey.ComicReaderLoading] = "Loading comic...",
            [UiTextKey.ComicReaderMapPreviousOrder] =
                "Apply mapped previous order",
            [UiTextKey.ComicReaderMetadataUnavailable] =
                "Comic reading metadata is unavailable; "
                + "no default progress was created.",
            [UiTextKey.ComicReaderMoveAfter] = "Move after target",
            [UiTextKey.ComicReaderMoveBefore] = "Move before target",
            [UiTextKey.ComicReaderMovePageDown] =
                "Move selected pages down",
            [UiTextKey.ComicReaderMovePageUp] =
                "Move selected pages up",
            [UiTextKey.ComicReaderMoveTargetPlaceholder] =
                "Choose target page",
            [UiTextKey.ComicReaderNaturalOrderRestored] =
                "Natural page order restored.",
            [UiTextKey.ComicReaderNeedsReconcile] =
                "The comic source changed. Review page mappings before reading.",
            [UiTextKey.ComicReaderNextPage] = "Next page",
            [UiTextKey.ComicReaderNotFound] = "Comic reading data was not found.",
            [UiTextKey.ComicReaderOpenFailed] = "The comic could not be opened.",
            [UiTextKey.ComicReaderPageImageUnavailable] =
                "The comic page could not be displayed. Retry the page.",
            [UiTextKey.ComicReaderOperationCancelled] =
                "The comic operation was cancelled.",
            [UiTextKey.ComicReaderOperationFailed] =
                "The comic operation did not complete.",
            [UiTextKey.ComicReaderOrderCustom] = "Custom",
            [UiTextKey.ComicReaderOrderFormat] = "Order: {0}",
            [UiTextKey.ComicReaderOrderNatural] = "Natural",
            [UiTextKey.ComicReaderOrderSource] = "Source",
            [UiTextKey.ComicReaderOrderUnknown] = "Unknown",
            [UiTextKey.ComicReaderPageFormat] = "Page {0} of {1}",
            [UiTextKey.ComicReaderPageIdentityFormat] =
                "Page ID: {0}; source order: {1}",
            [UiTextKey.ComicReaderPageNotFound] =
                "This comic page is no longer available.",
            [UiTextKey.ComicReaderPageRangeStart] = "Start page",
            [UiTextKey.ComicReaderPageRangeEnd] = "End page",
            [UiTextKey.ComicReaderPageRangeApply] = "Apply range",
            [UiTextKey.ComicReaderPageRangeInvalidFormat] =
                "Enter valid start and end pages from 1 to {0}; start must not come after end.",
            [UiTextKey.ComicReaderPageAccessibleNameFormat] = "{0}, {1}",
            [UiTextKey.ComicReaderPageSelectedSuffix] = "selected",
            [UiTextKey.ComicReaderPagesHeading] = "Pages",
            [UiTextKey.ComicReaderNoSelection] = "No pages selected.",
            [UiTextKey.ComicReaderExpand] = "Open comic editor",
            [UiTextKey.ComicReaderExpandedHeading] = "Comic editor",
            [UiTextKey.ComicReaderCloseExpanded] =
                "Close comic editor",
            [UiTextKey.ComicEditorFallbackName] = "Comic",
            [UiTextKey.ComicEditorWindowTitleFormat] =
                "Comic editor - {0}",
            [UiTextKey.ComicEditorWindowDescription] =
                "Change page order and review page mappings in this window. Changes are saved immediately.",
            [UiTextKey.ComicEditorAnotherOpen] =
                "Close the open comic window before opening another comic or another view of the same comic.",
            [UiTextKey.ComicEditorSourceChanged] =
                "The comic source changed. Close the editor and reload this comic before continuing.",
            [UiTextKey.ComicEditorCloseFailed] =
                "The comic editor could not close safely. The window and its write ownership were retained.",
            [UiTextKey.ComicReaderWriterUnavailable] =
                "Another comic window owns this comic. Close it before changing reading or editing data here.",
            [UiTextKey.ComicReaderStartReading] = "Start reading",
            [UiTextKey.ComicReaderContinueReading] =
                "Continue reading",
            [UiTextKey.ComicReaderNoSavedPosition] =
                "No reading position saved.",
            [UiTextKey.ComicReaderSavedPositionFormat] =
                "Saved position: page {0} of {1}",
            [UiTextKey.ComicReaderSavedPositionUnknown] =
                "Saved reading position is from an unavailable page source.",
            [UiTextKey.ComicReaderWindowTitleFormat] =
                "Comic reader - {0}",
            [UiTextKey.ComicReaderWindowDescription] =
                "Read this comic in a dedicated window. Reading positions are saved only after a page is shown.",
            [UiTextKey.ComicReaderAnotherWindowOpen] =
                "Close the open comic window before opening another view of this comic.",
            [UiTextKey.ComicReaderWindowSourceChanged] =
                "The comic source changed. Close this comic window and reload the comic before continuing.",
            [UiTextKey.ComicReaderWindowUnavailable] =
                "The comic window is unavailable in this space.",
            [UiTextKey.ComicReaderWindowCloseFailed] =
                "The comic window could not close safely. Its window and write ownership were retained.",
            [UiTextKey.ReadingProgressWindowTitle] = "Reading progress",
            [UiTextKey.ReadingProgressWindowOpenFailed] =
                "The reading progress window could not be opened.",
            [UiTextKey.ReadingProgressWindowOpenCleanupFailed] =
                "An earlier reading progress window could not close safely. Close it and try again.",
            [UiTextKey.ReadingProgressPageRangeFormat] =
                "Page {0} - showing {1}",
            [UiTextKey.ReadingProgressPageFormat] = "Page {0} of {1}",
            [UiTextKey.ReadingProgressChapterFormat] =
                "Chapter {0} of {1}",
            [UiTextKey.ReadingProgressKindComics] = "Comics",
            [UiTextKey.ReadingProgressKindEBooks] = "E-books",
            [UiTextKey.ReadingProgressSearchLabel] =
                "Find by display name or file name",
            [UiTextKey.ReadingProgressSearchPlaceholder] =
                "Enter a name",
            [UiTextKey.ReadingProgressSearchButtonText] = "Search",
            [UiTextKey.ReadingProgressClearSearchButtonText] = "Clear",
            [UiTextKey.ReadingProgressSearchResultsFormat] =
                "Search results: {0}",
            [UiTextKey.ReadingProgressComicEmpty] =
                "No comic reading positions were found in the current space.",
            [UiTextKey.ReadingProgressEBookEmpty] =
                "No E-book reading positions were found in the current space.",
            [UiTextKey.ReadingProgressComicSearchEmpty] =
                "No matching comic reading positions were found.",
            [UiTextKey.ReadingProgressEBookSearchEmpty] =
                "No matching E-book reading positions were found.",
            [UiTextKey.ReadingProgressPdfKind] = "PDF document",
            [UiTextKey.ReadingProgressEpubKind] = "EPUB E-book",
            [UiTextKey.ReadingProgressSavedAtFormat] = "Saved {0:g}",
            [UiTextKey.ReadingProgressItemAccessibleNameFormat] =
                "{0}; file {1}; {2}; identifier {3}",
            [UiTextKey.ReadingProgressPageEmpty] =
                "Try another page, or refresh to return to the first page.",
            [UiTextKey.ReadingProgressRetryPageFormat] =
                "Retry page {0}",
            [UiTextKey.ReadingProgressSearchLoadFailedFormat] =
                "Couldn’t load reading progress for “{0}”. Retrying uses this search.",
            [UiTextKey.ReadingProgressLoadFailed] =
                "Couldn’t load reading progress. Retry this page or refresh to start from the first page.",
            [UiTextKey.ReadingProgressSourceChanged] =
                "The selected item changed before it could be opened. The list has been refreshed.",
            [UiTextKey.ReadingProgressContinueFailed] =
                "The selected item could not be opened from reading progress.",
            [UiTextKey.ReadingProgressShowInLibrarySucceeded] =
                "The selected item is selected in the formal library.",
            [UiTextKey.ReadingProgressShowInLibrarySourceChanged] =
                "The reading record changed before it could be shown in the library. "
                + "Refresh and try again.",
            [UiTextKey.ReadingProgressShowInLibraryUnavailable] =
                "The selected item is no longer available in the formal library.",
            [UiTextKey.ReadingProgressShowInLibrarySuperseded] =
                "A newer main-window navigation replaced the show-in-library request.",
            [UiTextKey.ReadingProgressShowInLibraryShuttingDown] =
                "TraceFold is shutting down, so the item was not shown in the library.",
            [UiTextKey.ReadingProgressShowInLibraryPresentationFailed] =
                "The formal library was opened, but the selected item could not be "
                + "presented. Try the action again.",
            [UiTextKey.ReadingProgressShowInLibraryForegroundFailed] =
                "The item was selected in the formal library, but the TraceFold "
                + "main window could not be brought to the foreground. "
                + "Switch to the main window manually.",
            [UiTextKey.ReadingProgressShowInLibraryFailed] =
                "The selected item could not be shown in the formal library. "
                + "Try again.",
            [UiTextKey.ReadingProgressOpenCancelled] =
                "The continue operation was cancelled.",
            [UiTextKey.ReadingProgressCloseFailed] =
                "The reading progress window could not close safely.",
            [UiTextKey.ReadingProgressRefreshCompletedFormat] =
                "Refreshed; showing {0}.",
            [UiTextKey.EBookReaderSaveReadingSettings] = "Remember current reading settings",
            [UiTextKey.EBookReaderReadingSettingsSaved] =
                "Reading font size and body colors saved for this space.",
            [UiTextKey.EBookReaderReadingSettingsSessionOnly] =
                "Applied for this session only; reading settings could not be saved to disk.",
            [UiTextKey.EBookReaderReadingSettingsSaveFailedFormat] =
                "Could not save reading settings: {0}. The current reading appearance is unchanged.",
            [UiTextKey.EBookReaderOpening] =
                "Opening e-book...",
            [UiTextKey.EBookReaderPdfOpening] =
                "Opening PDF...",
            [UiTextKey.EBookReaderEpubOpening] =
                "Opening EPUB...",
            [UiTextKey.EBookReaderSourceUnavailable] =
                "The e-book is no longer available.",
            [UiTextKey.EBookReaderSourceChanged] =
                "The e-book or its library identity changed. Close and reopen the current item.",
            [UiTextKey.EBookReaderInvalidDocument] =
                "The selected file is not a readable e-book.",
            [UiTextKey.EBookReaderUnavailable] =
                "E-book reading is unavailable for this item.",
            [UiTextKey.EBookReaderPageFailed] =
                "The PDF page could not be displayed. Retry the page.",
            [UiTextKey.EBookReaderChapterFailed] =
                "The EPUB chapter could not be read. Retry the chapter.",
            [UiTextKey.EBookReaderOpenFailed] =
                "The e-book reader could not be opened.",
            [UiTextKey.EBookReaderPdfZoomPercentFormat] =
                "{0}%",
            [UiTextKey.EBookReaderPdfZoomValueAccessibleFormat] =
                "Current PDF zoom: {0}",
            [UiTextKey.EBookReaderPdfZoomRejectedFormat] =
                "The zoom change was not applied; the current zoom remains {0}.",
            [UiTextKey.EBookReaderPdfFitWidthAppliedFormat] =
                "PDF page fitted to the available width at {0}.",
            [UiTextKey.EBookReaderPdfFitWidthLimitedFormat] =
                "The zoom limit was reached; the actual zoom is {0}.",
            [UiTextKey.EBookReaderPdfFitWidthFailedFormat] =
                "The page could not be made to fit fully; the actual zoom is {0}.",
            [UiTextKey.EBookReaderPdfFitWidthUnavailable] =
                "The current PDF page width could not be measured.",
            [UiTextKey.EBookReaderPdfFitPageAppliedFormat] =
                "The complete PDF page is visible at {0}.",
            [UiTextKey.EBookReaderPdfFitPageLimitedFormat] =
                "The complete page does not fit at the 50% minimum; the actual zoom is {0}.",
            [UiTextKey.EBookReaderPdfFitPageFailedFormat] =
                "The page could not be made fully visible; the actual zoom is {0}.",
            [UiTextKey.EBookReaderPdfFitPageUnavailable] =
                "The current PDF page size or available viewport could not be measured.",
            [UiTextKey.EBookReaderPdfRotationAngleFormat] =
                "{0}°",
            [UiTextKey.EBookReaderPdfRotationAccessibleFormat] =
                "Current PDF rotation: {0} degrees",
            [UiTextKey.EBookReaderPdfRotationHelpText] =
                "Unavailable until the current PDF page has been published.",
            [UiTextKey.EBookReaderPdfRotationResetHelpText] =
                "Unavailable when the current PDF page is already at 0 degrees.",
            [UiTextKey.EBookReaderPdfRotationUnavailable] =
                "The current PDF page is not ready to rotate.",
            [UiTextKey.EBookReaderPdfRotationRestoreFailedFormat] =
                "The page rotated, but the previous stable zoom or top-left position could not be fully restored. Current zoom: {0}.",
            [UiTextKey.EBookReaderPagePositionFormat] =
                "Page {0} of {1}",
            [UiTextKey.EBookReaderChapterPositionFormat] =
                "Chapter {0} of {1}",
            [UiTextKey.EBookReaderPreviousPage] =
                "Previous page",
            [UiTextKey.EBookReaderNextPage] =
                "Next page",
            [UiTextKey.EBookReaderPreviousChapter] =
                "Previous chapter",
            [UiTextKey.EBookReaderNextChapter] =
                "Next chapter",
            [UiTextKey.EBookReaderPreviousPageName] =
                "Previous PDF page",
            [UiTextKey.EBookReaderNextPageName] =
                "Next PDF page",
            [UiTextKey.EBookReaderPreviousChapterName] =
                "Previous EPUB chapter",
            [UiTextKey.EBookReaderNextChapterName] =
                "Next EPUB chapter",
            [UiTextKey.EBookReaderPreviousNavigationHelpText] =
                "Unavailable when this is already the first page or chapter.",
            [UiTextKey.EBookReaderNextNavigationHelpText] =
                "Unavailable when this is already the last page or chapter.",
            [UiTextKey.EBookReaderChapterUnsupported] =
                "This chapter is SVG or another format that the plain-text reader does not display. Previous and next chapter navigation remain available.",
            [UiTextKey.EBookReaderChapterNoText] =
                "This chapter has no readable text body. Previous and next chapter navigation remain available.",
            [UiTextKey.EBookReaderChapterInvalid] =
                "This chapter's XHTML could not be read safely. Previous and next chapter navigation remain available.",
            [UiTextKey.EBookReaderChapterBudget] =
                "This chapter exceeds the bounded plain-text reading limits. Previous and next chapter navigation remain available.",
            [UiTextKey.EBookReaderChapterSearchNoMatch] =
                "No match was found in the current chapter.",
            [UiTextKey.EBookReaderChapterSearchMatchFormat] =
                "Match {0} of {1} in the current chapter.",
            [UiTextKey.EBookReaderChapterSearchLimitedFormat] =
                "Match {0} of {1}; the bounded in-chapter result limit was reached.",
            [UiTextKey.EBookReaderBookSearchSearching] =
                "Searching the readable EPUB chapters…",
            [UiTextKey.EBookReaderBookSearchNoMatchFormat] =
                "No match was found after scanning {1} chapters. {2} chapters could not be read.",
            [UiTextKey.EBookReaderBookSearchMatchFormat] =
                "Found {0} matches in {1} scanned chapters. {2} chapters could not be read.",
            [UiTextKey.EBookReaderBookSearchLimitedSuffix] =
                "The bounded scan stopped before the whole book was searched.",
            [UiTextKey.EBookReaderBookSearchFailed] =
                "The full-book search could not be completed.",
            [UiTextKey.EBookReaderBookSearchStaleResult] =
                "That result is no longer valid for the current text.",
            [UiTextKey.EBookReaderBookSearchHitPositionFormat] =
                "Chapter {0} of {1} · {2}",
            [UiTextKey.EBookReaderBookSearchHitAccessibleFormat] =
                "{0}. {1}",
            [UiTextKey.EBookReaderBookSearchReturnActionFormat] =
                "Return to chapter {0}",
            [UiTextKey.EBookReaderBookSearchReturnFailed] =
                "The chapter before the cross-chapter search could not "
                + "be restored. The return command remains available.",
            [UiTextKey.EBookReaderBookSearchReturnSelectionUnavailable] =
                "The chapter before the cross-chapter search was restored, "
                + "but the original text selection no longer matches the "
                + "published text exactly.",
            [UiTextKey.EBookReaderTocMissing] =
                "This EPUB has no usable table of contents. Previous and next chapter navigation remain available.",
            [UiTextKey.EBookReaderTocInvalid] =
                "The EPUB table of contents could not be read safely. Previous and next chapter navigation remain available.",
            [UiTextKey.EBookReaderTocNoSupportedTargets] =
                "The EPUB table of contents has no entries that map to verified spine chapters. Previous and next chapter navigation remain available.",
            [UiTextKey.EBookReaderTocFragmentChapterOnly] =
                "The selected contents entry has an in-chapter fragment. Plain-text mode opens its chapter but does not locate the exact paragraph.",
            [UiTextKey.EBookReaderTocFragmentLocated] =
                "The target text is selected in the current chapter.",
            [UiTextKey.EBookReaderTocFragmentUnavailable] =
                "The chapter opened, but the target text could not be uniquely identified in the published plain text.",
            [UiTextKey.EBookReaderTocFilterCountFormat] =
                "{0} of {1} contents entries match",
            [UiTextKey.EBookReaderTocFilterTooLongFormat] =
                "The contents filter is limited to {0} characters. Shorten it to filter the table of contents.",
            [UiTextKey.EBookReaderTocEntryIdentityFormat] =
                "Contents entry {0} · reading-order chapter {1}",
            [UiTextKey.EBookReaderTocEntryAccessibleFormat] =
                "{0}. {1}.",
            [UiTextKey.EBookReaderNavigationPageFormat] =
                "Physical page (1–{0})",
            [UiTextKey.EBookReaderNavigationChapterFormat] =
                "Reading-order chapter (1–{0})",
            [UiTextKey.EBookReaderNavigationPageAction] =
                "Go to page",
            [UiTextKey.EBookReaderNavigationChapterAction] =
                "Go to chapter",
            [UiTextKey.EBookReaderNavigationPageAccessibleFormat] =
                "Enter a physical page number from 1 to {0} and go to that page",
            [UiTextKey.EBookReaderNavigationChapterAccessibleFormat] =
                "Enter a reading-order chapter number from 1 to {0} and go to that chapter",
            [UiTextKey.EBookReaderNavigationInvalidFormat] =
                "Enter a whole number from 1 to {0}. The current reading position was not changed.",
            [UiTextKey.EBookReaderBookmarkSaved] =
                "Bookmark saved for the currently displayed position.",
            [UiTextKey.EBookReaderBookmarkDeleted] =
                "Bookmark deleted.",
            [UiTextKey.EBookReaderBookmarkRenamed] =
                "Bookmark renamed. Its position and order were not changed.",
            [UiTextKey.EBookReaderBookmarkRenameConflict] =
                "The bookmark changed in another window or operation. Select it again and retry.",
            [UiTextKey.EBookReaderBookmarkDeleteTitle] =
                "Delete bookmark",
            [UiTextKey.EBookReaderBookmarkDeleteConfirmationFormat] =
                "Delete bookmark “{0}” from “{1}” at {2}? This cannot be undone.",
            [UiTextKey.EBookReaderBookmarkDeleteConfirm] =
                "Delete bookmark",
            [UiTextKey.EBookReaderBookmarkDeleteConflict] =
                "The bookmark changed in another window or operation. Nothing was deleted.",
            [UiTextKey.EBookReaderBookmarkDeleteDialogName] =
                "Confirm bookmark deletion",
            [UiTextKey.EBookReaderBookmarkUnavailable] =
                "That bookmark or source position is no longer available.",
            [UiTextKey.EBookReaderBookmarkFull] =
                "This book already has the maximum number of bookmarks.",
            [UiTextKey.EBookReaderBookmarkRefreshFailed] =
                "The bookmark operation completed, but the bookmark list could not be refreshed. Reopen the reader to retry the list.",
            [UiTextKey.EBookReaderBookmarkPersistenceFailed] =
                "The bookmark operation could not be completed. Reading remains available.",
            [UiTextKey.EBookReaderBookmarkAccessibleNameFormat] =
                "{0}, {1}",
            [UiTextKey.EBookReaderBookmarkFilterSummaryFormat] =
                "Showing {0} of {1} bookmarks",
            [UiTextKey.EBookReaderBookmarkFilterNoMatches] =
                "No bookmarks in this book match the filter.",
            [UiTextKey.EBookReaderBookmarkFilterTooLongFormat] =
                "The bookmark filter cannot exceed {0} UTF-16 characters. Clear it and enter a shorter filter.",
            [UiTextKey.EBookReaderBookmarkSelectionInvalid] =
                "The selected text cannot be saved as a stable bookmark. Select it again and retry.",
            [UiTextKey.EBookReaderBookmarkSelectionUnavailable] =
                "The chapter opened, but the saved text selection no longer matches the published text.",
            [UiTextKey.EBookReaderBookmarkSelectionRestored] =
                "The bookmark was opened and its text selection was restored.",
            [UiTextKey.EBookReaderBookmarkSelectionPositionFormat] =
                "{0} · text selection",
            [UiTextKey.EBookReaderPreviousBookmark] =
                "Previous bookmark",
            [UiTextKey.EBookReaderNextBookmark] =
                "Next bookmark",
            [UiTextKey.EBookReaderBookmarkNavigationHelp] =
                "Navigate only the bookmarks currently shown by the filter, "
                + "in reading order. Selecting a bookmark does not jump until "
                + "you use a bookmark action.",
            [UiTextKey
                .EBookReaderBookmarkNavigationSelectionPositionFormat] =
                "Selected bookmark: {0} ({1} of {2} in the current "
                + "filtered list)",
            [UiTextKey.EBookBookmarkSearchHeading] =
                "Find bookmarks in this space",
            [UiTextKey.EBookBookmarkSearchPlaceholder] =
                "Enter a bookmark label or book title",
            [UiTextKey.EBookBookmarkSearchBoxAutomationName] =
                "Search all persistent ebook bookmarks in this space",
            [UiTextKey.EBookBookmarkSearchAction] =
                "Search bookmarks",
            [UiTextKey.EBookBookmarkSearchCancel] =
                "Cancel search",
            [UiTextKey.EBookBookmarkSearchClear] =
                "Clear",
            [UiTextKey.EBookBookmarkSearchInvalid] =
                "Enter a bookmark label or book title of 1 to 128 characters.",
            [UiTextKey.EBookBookmarkSearchSearching] =
                "Searching saved bookmarks…",
            [UiTextKey.EBookBookmarkSearchNoBookmarks] =
                "No available ebook bookmarks were found in this space.",
            [UiTextKey.EBookBookmarkSearchNoMatch] =
                "No available bookmark matches that name.",
            [UiTextKey.EBookBookmarkSearchMatchFormat] =
                "Found {0} matching bookmark(s).",
            [UiTextKey.EBookBookmarkSearchLimitedSuffix] =
                "Only the first 64 are shown.",
            [UiTextKey.EBookBookmarkSearchMoreSuffix] =
                "Use Next page to see more.",
            [UiTextKey.EBookBookmarkSearchPageLoading] =
                "Loading another page of saved bookmarks…",
            [UiTextKey.EBookBookmarkSearchPagePositionFormat] =
                "Page {0}, {1} result(s) on this page",
            [UiTextKey.EBookBookmarkSearchPreviousPage] =
                "Previous",
            [UiTextKey.EBookBookmarkSearchPreviousPageAccessible] =
                "Show the previous page of bookmark search results",
            [UiTextKey.EBookBookmarkSearchNextPage] =
                "Next",
            [UiTextKey.EBookBookmarkSearchNextPageAccessible] =
                "Show the next page of bookmark search results",
            [UiTextKey.EBookBookmarkSearchFailed] =
                "The bookmark search did not complete.",
            [UiTextKey.EBookBookmarkSearchStale] =
                "That bookmark result is no longer current. Search again.",
            [UiTextKey.EBookBookmarkSearchTargetUnavailable] =
                "The selected book is no longer available in this space.",
            [UiTextKey.EBookBookmarkSearchOpened] =
                "Opened the selected bookmark.",
            [UiTextKey.EBookBookmarkSearchOpenedBookOnly] =
                "The book opened, but the bookmark could not be restored.",
            [UiTextKey.EBookBookmarkSearchOpen] =
                "Open this bookmark",
            [UiTextKey.EBookBookmarkSearchOpenAutomationNameFormat] =
                "Open bookmark {1} in book {0}",
            [UiTextKey.EBookBookmarkSearchHitAccessibleFormat] =
                "Book {0}, bookmark {1}, {2}",
            [UiTextKey.EBookBookmarkSearchBookTitleMatch] =
                "Book title match",
            [UiTextKey.EBookBookmarkSearchLabelMatch] =
                "Bookmark name match",
            [UiTextKey.EBookBookmarkSearchBothMatch] =
                "Book title and bookmark name match",
            [UiTextKey.EBookBookmarkSearchPdfPositionFormat] =
                "PDF page {0}/{1}",
            [UiTextKey.EBookBookmarkSearchEpubPositionFormat] =
                "EPUB chapter {0}/{1}",
            [UiTextKey.EBookBookmarkSearchPreview] =
                "Preview selected text",
            [UiTextKey.EBookBookmarkSearchHidePreview] =
                "Hide selected text",
            [UiTextKey.EBookBookmarkSearchPreviewLoading] =
                "Checking the saved text selection…",
            [UiTextKey.EBookBookmarkSearchPreviewUnavailable] =
                "The saved text selection could not be verified.",
            [UiTextKey.EBookBookmarkSearchPreviewAccessibleFormat] =
                "Preview selected text from bookmark {1} in book {0}",
            [UiTextKey.EBookBookmarkSearchHidePreviewAccessibleFormat] =
                "Hide selected text from bookmark {1} in book {0}",
            [UiTextKey.EBookBookmarkSearchPreviewTextAccessibleFormat] =
                "Selected text preview: {0}",
            [UiTextKey.EBookBookmarkSearchBatchSelectionUnsupported] =
                "The library is in multi-selection mode. Cancel the multiple selection, leaving only the ebook to open or no selected items, and then open the bookmark again.",
            [UiTextKey.EBookReaderProgressSaving] = "Saving reading position…",
            [UiTextKey.EBookReaderProgressSaved] =
                "Reading position saved.",
            [UiTextKey.EBookReaderProgressSaveFailed] =
                "This page or chapter is available, but its reading position could not be saved.",
            [UiTextKey.EBookReaderProgressRestoreFailed] =
                "The saved reading position could not be read. The reader used the latest position available in this session.",
            [UiTextKey.EBookReaderProgressRestoreInvalid] =
                "The saved reading position no longer matches this book. The reader used the first available position.",
            [UiTextKey.ComicReaderPreviousPage] = "Previous page",
            [UiTextKey.ComicReaderProgressSaved] =
                "Comic reading position saved.",
            [UiTextKey.ComicReaderPageWaitingForDisplay] =
                "Waiting for the page to be displayed.",
            [UiTextKey.ComicReaderReadingCanvasAccessibleName] =
                "Comic reading canvas. Use the Left and Right arrow keys to change pages in the selected reading direction when this canvas has focus.",
            [UiTextKey.ComicReaderReadingDirection] =
                "Reading direction",
            [UiTextKey.ComicReaderReadingDirectionLeftToRightLabel] =
                "Left to right",
            [UiTextKey.ComicReaderReadingDirectionRightToLeftLabel] =
                "Right to left",
            [UiTextKey.ComicReaderReadingPageLayout] =
                "Page layout",
            [UiTextKey.ComicReaderReadingPageLayoutSingleLabel] =
                "Single page",
            [UiTextKey.ComicReaderReadingPageLayoutDoubleLabel] =
                "Two pages",
            [UiTextKey.ComicReaderReadingPageLayoutContinuousLabel] =
                "Continuous",
            [UiTextKey.ComicReaderReadingPageInvalid] =
                "Enter a whole page number.",
            [UiTextKey.ComicReaderReadingPageRangeFormat] =
                "Enter a page number from 1 to {0}.",
            [UiTextKey.ComicReaderReadingPageUnavailable] =
                "Page navigation is unavailable because the comic session or page order changed.",
            [UiTextKey.ComicReaderPagePresentedForSave] =
                "Page displayed. Saving reading position.",
            [UiTextKey.ComicReaderReadingPositionNotSaved] =
                "The reading position was not saved.",
            [UiTextKey.ComicReaderReadingPositionAlreadyCurrent] =
                "The current page is already the saved reading position.",
            [UiTextKey.ComicReaderReady] = "Ready to read.",
            [UiTextKey.ComicReaderReconciliationApplied] =
                "Comic source reconciliation applied.",
            [UiTextKey.ComicReaderReconciliationHeading] =
                "Review comic page mapping",
            [UiTextKey.ComicReaderReconciliationRejected] =
                "The comic source reconciliation was rejected; reading remains blocked.",
            [UiTextKey.ComicReaderReconciliationSummaryFormat] =
                "{0} page mappings; previous source {1}; current source {2}.",
            [UiTextKey.ComicReaderRedo] = "Redo",
            [UiTextKey.ComicReaderRedoApplied] = "Comic order redone.",
            [UiTextKey.ComicReaderRejectReconciliation] =
                "Reject reconciliation",
            [UiTextKey.ComicReaderResetNatural] = "Use natural order",
            [UiTextKey.ComicReaderResetSource] = "Use source order",
            [UiTextKey.ComicReaderReverseSelection] =
                "Reverse selected pages",
            [UiTextKey.ComicReaderSaveBookmark] = "Save bookmark",
            [UiTextKey.ComicReaderServiceUnavailable] =
                "Comic reading is not available in this space.",
            [UiTextKey.ComicReaderSessionCleanupFailed] =
                "The comic reader closed with a cleanup problem.",
            [UiTextKey.ComicReaderSelectionSummaryFormat] =
                "Selected pages: {0}",
            [UiTextKey.ComicReaderSortNameAscending] =
                "Name, natural ascending",
            [UiTextKey.ComicReaderSortNameDescending] =
                "Name, natural descending",
            [UiTextKey.ComicReaderSortTime] = "By page time",
            [UiTextKey.ComicReaderSortTimeAscending] =
                "Time, ascending",
            [UiTextKey.ComicReaderSortTimeDescending] =
                "Time, descending",
            [UiTextKey.ComicReaderSourceKindChanged] =
                "The comic source type changed; reading is blocked.",
            [UiTextKey.ComicReaderSourceOrderRestored] =
                "Source archive page order restored.",
            [UiTextKey.ComicReaderTransferBookmarks] =
                "Transfer mapped bookmarks",
            [UiTextKey.ComicReaderTransferProgress] =
                "Transfer mapped reading position",
            [UiTextKey.ComicReaderThumbnailUnavailable] =
                "Thumbnail unavailable",
            [UiTextKey.ComicReaderTimeSortUnavailable] =
                "Page time sorting is disabled because this comic source "
                + "does not provide a trusted per-page timestamp.",
            [UiTextKey.ComicReaderTimeSortAvailable] =
                "Page time sorting uses available last-write evidence, never "
                + "a substituted creation time.",
            [UiTextKey.ComicReaderTimeSortUnknownWarning] =
                "Pages with unknown time are placed last.",
            [UiTextKey.ComicReaderTimeSortIncomparableWarning] =
                "Pages with incompatible time evidence are placed last.",
            [UiTextKey.ComicReaderTimeSortZoneWarning] =
                "ZIP times are unverified wall times with unknown time zone; "
                + "their relative order is not proof of a correct source clock.",
            [UiTextKey.ComicReaderUnavailable] = "Comic reading is unavailable.",
            [UiTextKey.ComicReaderUndo] = "Undo",
            [UiTextKey.ComicReaderUndoApplied] = "Comic order undone.",
            [UiTextKey.ComicReaderUseNaturalOrder] =
                "Use natural order",
            [UiTextKey.ComicReaderUseSourceOrder] = "Use source order",
            [UiTextKey.ComicReaderWriteFailedFormat] =
                "Comic update did not apply ({0}).",
            [UiTextKey.ComicReaderZoom] = "Zoom",
            [UiTextKey.TaxonomyKindAuthor] = "Author",
            [UiTextKey.TaxonomyKindSeries] = "Series",
            [UiTextKey.TaxonomyKindTag] = "Tag",
            [UiTextKey.TaxonomyNameRequired] = "Enter a term name.",
            [UiTextKey.TaxonomyCreated] = "Term created.",
            [UiTextKey.TaxonomyInvalidName] = "Enter a valid term name.",
            [UiTextKey.TaxonomySelectFirst] = "Select a term first.",
            [UiTextKey.TaxonomyNameConflictRefresh] =
                "The term name already exists. Refresh and try again.",
            [UiTextKey.TaxonomyNameConflictCanMerge] =
                "The term name already exists; merge with it instead.",
            [UiTextKey.TaxonomyNotFound] = "The term no longer exists.",
            [UiTextKey.TaxonomyRenameFailed] =
                "The term could not be renamed. Try again.",
            [UiTextKey.TaxonomyRenamed] = "Term renamed.",
            [UiTextKey.TaxonomySelectToMerge] =
                "Select the terms to merge first.",
            [UiTextKey.TaxonomyMerged] = "Terms merged.",
            [UiTextKey.TaxonomySelectToDelete] =
                "Select the terms to delete first.",
            [UiTextKey.TaxonomyDeleted] = "Terms deleted.",
            [UiTextKey.TaxonomyUndoCompleted] =
                "The last taxonomy maintenance action was undone.",
            [UiTextKey.TaxonomyOperationFailed] =
                "The term operation failed. Try again.",
            [UiTextKey.TaxonomyQueryChangedSelectionCleared] =
                "The filters changed, so the selection was cleared.",
            [UiTextKey.TaxonomyLoadFailed] =
                "Terms could not be loaded. Try again.",
            [UiTextKey.TaxonomyUndoBannerFormat] =
                "The last taxonomy maintenance action can be undone: "
                + "{0} media records and {1} terms were affected.",
            [UiTextKey.TaxonomyDeleteBlockedFormat] =
                "{0} selected terms are still referenced by media and cannot be deleted.",
            [UiTextKey.TaxonomyErrorSelectionInvalid] =
                "The selection is no longer valid. Refresh and try again.",
            [UiTextKey.TaxonomyErrorNotFound] =
                "A term no longer exists. Refresh and try again.",
            [UiTextKey.TaxonomyErrorKindMismatch] =
                "The selected terms have different kinds. Select them again.",
            [UiTextKey.TaxonomyErrorTargetInvalid] =
                "The merge target is invalid. Select it again.",
            [UiTextKey.TaxonomyErrorNameInvalid] =
                "Enter a valid term name.",
            [UiTextKey.TaxonomyErrorNameConflict] =
                "The target name already exists. Select another target.",
            [UiTextKey.TaxonomyErrorPreviewStale] =
                "The merge preview expired. Review it again.",
            [UiTextKey.TaxonomyErrorDeleteInUse] =
                "The selected terms are referenced by media and cannot be deleted.",
            [UiTextKey.TaxonomyErrorUndoUnavailable] =
                "There is no taxonomy action available to undo.",
            [UiTextKey.TaxonomyErrorUndoConflict] =
                "Related media changed, so the action cannot be undone safely.",
            [UiTextKey.TaxonomyMaintenanceFailedFormat] = "{0} failed. Try again.",
            [UiTextKey.TaxonomyOperationMerge] = "Merge",
            [UiTextKey.TaxonomyOperationDelete] = "Delete",
            [UiTextKey.TaxonomyOperationUndo] = "Undo",
            [UiTextKey.TaxonomyCreateTermTitleFormat] = "Create {0} term",
            [UiTextKey.TaxonomyRenameTermTitle] = "Rename term",
            [UiTextKey.TaxonomyTermNamePlaceholder] = "Term name",
            [UiTextKey.TaxonomyTermNameInputName] = "Enter a term name",
            [UiTextKey.TaxonomyNameDialogName] = "Term name dialog",
            [UiTextKey.CommonConfirm] = "OK",
            [UiTextKey.CommonCancel] = "Cancel",
            [UiTextKey.CommonListSeparator] = ", ",
            [UiTextKey.ConflictRegistrationIncoming] =
                "Inbox file",
            [UiTextKey.ConflictRegistrationRegistered] =
                "Registered in library",
            [UiTextKey.ConflictRegistrationUnregistered] =
                "Unregistered library file",
            [UiTextKey.ConflictReasonNew] = "New file",
            [UiTextKey.ConflictReasonName] = "Same filename",
            [UiTextKey.ConflictReasonContent] = "Same content",
            [UiTextKey.ConflictReasonConfirm] = "Needs confirmation",
            [UiTextKey.ConflictValueUnset] = "Not set",
            [UiTextKey.BatchMetadataInvalidOperation] =
                "The batch metadata operation is invalid.",
            [UiTextKey.BatchMetadataInputInvalid] =
                "The batch metadata input is invalid. Review it and try again.",
            [UiTextKey.BatchMetadataAddSelectionRequired] =
                "Select at least one author or tag to add.",
            [UiTextKey.BatchMetadataRemoveSelectionRequired] =
                "Select at least one author or tag to remove.",
            [UiTextKey.BatchMetadataReplaceFieldRequired] =
                "Enable at least one field to replace.",
            [UiTextKey.BatchMetadataReplaceValueOrClear] =
                "Every enabled replacement field needs a value or an explicit clear.",
            [UiTextKey.BatchMetadataVersionConflict] =
                "The selected records changed; the input was kept. Submit again.",
            [UiTextKey.BatchMetadataSelectionChanged] =
                "The selection changed; the input was kept. Select again and retry.",
            [UiTextKey.BatchMetadataIncomplete] =
                "Batch metadata editing did not complete; "
                + "the input was kept and can be retried.",
            [UiTextKey.BatchMetadataUpdatedFormat] =
                "Updated details for {0} items; {1} were unchanged.",
            [UiTextKey.NamingRulePrefix] = "Add prefix",
            [UiTextKey.NamingRuleSuffix] = "Add suffix",
            [UiTextKey.NamingRuleReplace] = "Replace text",
            [UiTextKey.NamingRuleRemoveText] = "Remove text",
            [UiTextKey.NamingRuleRemoveBrackets] = "Remove bracketed text",
            [UiTextKey.NamingRuleCase] = "Letter case",
            [UiTextKey.NamingRuleSequence] = "Add sequence",
            [UiTextKey.NamingRuleMetadataTemplate] = "Metadata template",
            [UiTextKey.NamingRuleUnknown] = "Unknown rule",
            [UiTextKey.NamingRuleSequenceSummaryFormat] =
                "{0}, +{1}, {2} digits",
            [UiTextKey.NamingErrorEmpty] =
                "The generated display name cannot be empty.",
            [UiTextKey.NamingErrorTooLong] =
                "The generated display name is too long.",
            [UiTextKey.NamingErrorPlaceholderMissing] =
                "Some files do not contain the data required by the template.",
            [UiTextKey.NamingErrorSequenceInvalid] =
                "The sequence parameters are invalid.",
            [UiTextKey.NamingErrorReplaceSearchEmpty] =
                "A replace rule requires search text.",
            [UiTextKey.NamingErrorRemoveTextEmpty] =
                "A remove-text rule requires text to remove.",
            [UiTextKey.NamingErrorPlaceholderUnknown] =
                "The naming template contains an unsupported placeholder.",
            [UiTextKey.LibraryBatchDialogPreviewInvalid] =
                "The preview contains errors. Fix them before applying.",
            [UiTextKey.LibraryBatchDialogPersistenceFailed] =
                "Saving failed; the current input was kept so it can be retried.",
            [UiTextKey.LibraryBatchDialogNoChanges] =
                "The current settings would not change anything.",
            [UiTextKey.LibraryBatchDialogIncomplete] =
                "Batch editing did not complete; "
                + "the current input was kept and can be retried.",
            [UiTextKey.LibraryBatchDialogCannotApply] =
                "The current settings cannot be applied.",
            [UiTextKey.LibraryBatchDialogUpdatedFormat] =
                "Updated {0} items; {1} were unchanged.",
            [UiTextKey.LibraryBatchDialogCancelled] =
                "Batch editing was cancelled; the current input was kept.",
            [UiTextKey.TaxonomyMergePreselectedMissing] =
                "The preselected merge target no longer exists. Select another target.",
            [UiTextKey.TaxonomyMergeSelectTarget] =
                "Select an existing term as the target.",
            [UiTextKey.TaxonomyMergeSameKindRequired] =
                "The merge target must have the same term kind.",
            [UiTextKey.TaxonomyMergeSourceRequired] =
                "Keep at least one source term to merge.",
            [UiTextKey.TaxonomyMergeCompletedFormat] =
                "Terms merged: {0} inbox records and {1} library records were updated.",
            [UiTextKey.TaxonomyMergeCancelled] =
                "Merge cancelled; the current input was kept.",
            [UiTextKey.TaxonomyMergeErrorSelectionInvalid] =
                "The merge selection is no longer valid. Select again.",
            [UiTextKey.TaxonomyMergeErrorNotFound] =
                "A source or target term no longer exists. Refresh and try again.",
            [UiTextKey.TaxonomyMergeErrorKindMismatch] =
                "Source and target terms must have the same kind.",
            [UiTextKey.TaxonomyMergeErrorTargetInvalid] =
                "The merge target is invalid. Select it again.",
            [UiTextKey.TaxonomyMergeErrorNameInvalid] =
                "Enter a valid target name.",
            [UiTextKey.TaxonomyMergeErrorNameConflict] =
                "That name belongs to another term. Use it as the merge target.",
            [UiTextKey.TaxonomyMergeErrorPreviewStale] =
                "The merge preview expired. Select the target again.",
            [UiTextKey.TaxonomyMergeErrorIncomplete] =
                "Merge did not complete; the current input was kept and can be retried.",
            [UiTextKey.TaxonomyMergeLocationInbox] = "Inbox",
            [UiTextKey.TaxonomyMergeLocationLibrary] = "Library",
            [UiTextKey.TaxonomyMergeNoRelevantTerms] = "No relevant terms",
            [UiTextKey.LibraryMissingRemoveWarning] =
                "Only the TraceFold record will be removed; "
                + "disk files are not deleted. E-book bookmarks and automatic "
                + "reading progress for this record will also be deleted. "
                + "This cannot be undone.",
            [UiTextKey.LibraryMissingRemoveWarningName] =
                "Remove only the TraceFold record without deleting disk files; "
                + "its e-book bookmarks and automatic reading progress will "
                + "also be deleted; "
                + "this cannot be undone",
            [UiTextKey.LibraryMissingRemoveTitle] =
                "Remove missing record",
            [UiTextKey.LibraryMissingRemovePrimary] = "Remove record",
            [UiTextKey.LibraryMissingRemoveDialogName] =
                "Confirm missing library record removal",
            [UiTextKey.TaxonomyDeleteListAccessibleName] =
                "Unused terms to delete",
            [UiTextKey.TaxonomyDeleteWarning] =
                "The following unused terms will be removed from the software "
                + "taxonomy. Actual files will not be changed.",
            [UiTextKey.TaxonomyDeleteTitleFormat] =
                "Delete {0} unused terms",
            [UiTextKey.TaxonomyDeletePrimary] = "Delete",
            [UiTextKey.TaxonomyDeleteDialogName] =
                "Confirm unused term deletion",
            [UiTextKey.AudioPlay] = "Play",
            [UiTextKey.AudioPause] = "Pause",
            [UiTextKey.AudioPrevious] = "Previous track",
            [UiTextKey.AudioNext] = "Next track",
            [UiTextKey.AudioPlaySelected] = "Play selected track",
            [UiTextKey.AudioPlayAlbum] = "Play album",
            [UiTextKey.AudioLibraryPlaySuperseded] =
                "The selection or queue changed. Playback did not start. "
                + "Check the current track and try again.",
            [UiTextKey.AudioPlayAlbumUnavailable] =
                "The selected track does not have a reliable album and album artist, so the existing queue was kept.",
            [UiTextKey.AudioAppendAlbum] =
                "Add album to current queue",
            [UiTextKey.AudioAppendAlbumAddedFormat] =
                "Added {0} album tracks to the current queue.",
            [UiTextKey.AudioAppendAlbumAlreadyQueued] =
                "All tracks in the selected album are already in the current queue.",
            [UiTextKey.AudioAppendAlbumUnavailable] =
                "The selected album is incomplete or its identity changed, so the existing queue was kept.",
            [UiTextKey.AudioAppendAlbumQueueFull] =
                "The album was not added because the whole batch would exceed the 512-track queue limit; the existing queue was kept.",
            [UiTextKey.AudioAppendSelected] = "Add to current queue",
            [UiTextKey.AudioAppendAddedFormat] =
                "Added {0} to the current queue.",
            [UiTextKey.AudioAppendAlreadyQueued] =
                "The selected track is already in the current queue.",
            [UiTextKey.AudioBatchAppendAddedFormat] =
                "Added {0} selected audio tracks to the current queue; skipped {1} already queued duplicates.",
            [UiTextKey.AudioBatchAppendAddedToEmptyFormat] =
                "Added {0} selected audio tracks to the empty queue; playback remains paused and does not start automatically.",
            [UiTextKey.AudioBatchAppendAlreadyQueuedFormat] =
                "No tracks were added; all {0} selected audio tracks are already in the current queue.",
            [UiTextKey.AudioBatchAppendQueueFull] =
                "The selected audio batch would exceed the 512-track queue limit after duplicate removal; no tracks were added and the existing queue was kept.",
            [UiTextKey.AudioBatchAppendUnavailable] =
                "Only two or more currently available Active audio tracks from the current unchanged selection can be appended as one batch; the queue was not changed.",
            [UiTextKey.AudioBatchPlayNextPlacedFormat] =
                "Placed the selected audio tracks immediately after the current track: added {0}, moved {1}; playback remains in its current state.",
            [UiTextKey.AudioBatchPlayNextAlreadyPlaced] =
                "The selected audio tracks are already immediately after the current track; the queue did not change and playback remains in its current state.",
            [UiTextKey.AudioBatchPlayNextQueueFull] =
                "The selected audio batch would exceed the 512-track queue limit, so no tracks were moved or added; the existing queue was kept.",
            [UiTextKey.AudioBatchPlayNextAmbiguous] =
                "A selected audio track matches more than one entry in the current queue, so the move target is ambiguous; the existing queue was kept.",
            [UiTextKey.AudioBatchPlayNextConflict] =
                "The selected audio entries conflict with the current queue identity; the existing queue was kept.",
            [UiTextKey.AudioBatchPlayNextUnavailable] =
                "At least two currently available selected audio tracks can be placed after the current track only when a current track exists and shuffle or single-track repeat is off; the existing queue was kept.",
            [UiTextKey.AudioBatchPlayNextFailed] =
                "The selected audio tracks could not be placed after the current track; the existing queue was kept.",
            [UiTextKey.AudioPlayNextSelected] = "Play next",
            [UiTextKey.AudioInsertedNextFormat] =
                "Inserted {0} after the current track.",
            [UiTextKey.AudioMovedNextFormat] =
                "Moved {0} after the current track.",
            [UiTextKey.AudioInsertNextNoChange] =
                "The selected track is already current or next.",
            [UiTextKey.AudioQueueEditSuperseded] =
                "The selection or queue changed. This action left the queue unchanged. "
                + "Check the current track and try again.",
            [UiTextKey.AudioInsertNextUnavailable] =
                "Playing next cannot be chosen in shuffle or single-track repeat mode.",
            [UiTextKey.AudioInsertNextAmbiguous] =
                "The selected audio already appears more than once in this queue. The current order was kept; remove one duplicate before choosing play next.",
            [UiTextKey.AudioQueueFull] =
                "The playback queue is full, so the selected track was not inserted.",
            [UiTextKey.AudioQueueHeading] = "Playback queue",
            [UiTextKey.AudioQueueHeadingCountFormat] =
                "Playback queue · Total tracks: {0}",
            [UiTextKey.AudioQueueHeadingPositionFormat] =
                "Playback queue · Track {0} of {1}",
            [UiTextKey.AudioQueueItemDurationAccessibleFormat] =
                "Duration {0}",
            [UiTextKey.AudioQueueItemDurationUnknownAccessible] =
                "Duration unknown",
            [UiTextKey.AudioQueueKnownDurationFormat] =
                "Total duration: {0}",
            [UiTextKey.AudioQueueKnownDurationPartialFormat] =
                "Known duration: {0}; {1} more tracks have unknown duration.",
            [UiTextKey.AudioQueueDurationAllUnknownFormat] =
                "Total duration unknown; no duration metadata is available for {0} tracks.",
            [UiTextKey.AudioQueueEmpty] = "The playback queue is empty.",
            [UiTextKey.AudioClearQueueNotSaved] =
                "The playback queue was cleared in this session, "
                + "but the change was not saved.",
            [UiTextKey.AudioClearQueueConflict] =
                "The playback queue was cleared in this session, but the "
                + "saved queue changed elsewhere and this clear was not saved.",
            [UiTextKey.AudioUndoClearQueue] = "Undo clear",
            [UiTextKey.AudioClearQueueUndone] =
                "The queue was restored and remains paused.",
            [UiTextKey.AudioClearQueueUndoUnavailable] =
                "That clear can no longer be undone because the queue or "
                + "session changed.",
            [UiTextKey.AudioUndoRemoveQueueEntry] =
                "Undo remove",
            [UiTextKey.AudioQueueEntryRemovedFormat] =
                "Removed {0} from the playback queue.",
            [UiTextKey.AudioQueueEntryRemovalUnavailable] =
                "The queue entry was not removed because the queue changed "
                + "or the entry is no longer present.",
            [UiTextKey.AudioQueueEntryRemovalUndoneFormat] =
                "Restored {0} at its previous queue position. Playback was "
                + "not started.",
            [UiTextKey.AudioQueueEntryRemovalUndoUnavailable] =
                "That removal can no longer be undone because the queue or "
                + "session changed.",
            [UiTextKey.AudioLocateCurrentQueueItem] =
                "Locate current track",
            [UiTextKey.AudioCurrentQueueItemLocated] =
                "The current track is visible in the queue.",
            [UiTextKey.AudioQueueLocateLabel] =
                "Find a track in this queue",
            [UiTextKey.AudioQueueLocatePlaceholder] =
                "Display name, artist, album, or song title",
            [UiTextKey.AudioQueueLocateAction] =
                "Find in queue",
            [UiTextKey.AudioQueueLocatePrompt] =
                "Search again to locate matching entries in the current queue.",
            [UiTextKey.AudioQueueSongTitleFormat] =
                "Song title: {0}",
            [UiTextKey.AudioQueueLocateDescriptionFormat] =
                "{0}; {1}",
            [UiTextKey.AudioQueueLocateMetadataPending] =
                "Loading the current queue metadata. The submitted search "
                + "will run automatically when the metadata is available.",
            [UiTextKey.AudioQueueLocateMetadataUnavailable] =
                "Some queue entries still have unavailable metadata, so "
                + "matching entries cannot be confirmed.",
            [UiTextKey.AudioQueueLocatePartialLoadingFormat] =
                "Showing {0} of {1} confirmed matches. {2} queue entries are "
                + "still loading and the results will update automatically.",
            [UiTextKey.AudioQueueLocatePartialUnavailableFormat] =
                "Showing {0} of {1} confirmed matches. {2} queue entries have "
                + "unavailable metadata, so the results may be incomplete.",
            [UiTextKey.AudioQueueLocateEmpty] =
                "No entries in the current queue match that display name, artist, album, or song title.",
            [UiTextKey.AudioQueueLocateFoundFormat] =
                "{0} matching queue entries found.",
            [UiTextKey.AudioQueueLocateLimitedFormat] =
                "Showing the first {0} matching queue entries; refine the search to narrow the results.",
            [UiTextKey.AudioQueueLocateRangeFormat] =
                "Showing {0} of {1} matching queue entries.",
            [UiTextKey.AudioQueueLocateShowMore] =
                "Show more matches",
            [UiTextKey.AudioQueueLocateFocusingFormat] =
                "Locating \"{0}\" in the queue. Playback is unchanged.",
            [UiTextKey.AudioQueueLocateFocusFailed] =
                "The matching result is still listed, but its queue row "
                + "could not be focused. Scroll the queue below or try again.",
            [UiTextKey.AudioQueueLocateLocatedFormat] =
                "{0} is visible in the queue. Playback was not changed.",
            [UiTextKey.AudioQueuePositionFormat] =
                "Queue position {0} of {1}",
            [UiTextKey.AudioQueueEntryIdFormat] =
                "Entry ID: {0}",
            [UiTextKey.AudioQueueLocateResultAccessibleFormat] =
                "{0}; {1}; {2}; Entry ID: {3}",
            [UiTextKey.AudioQueueLocateResultWithSongTitleAccessibleFormat] =
                "{0}; {1}; {2}; {3}; Entry ID: {4}",
            [UiTextKey.AudioQueueLocateSwitchToTrackAccessibleFormat] =
                "Switch to this track: {0}, {1}",
            [UiTextKey.AudioShowCurrentTrackInLibrary] =
                "Show in library",
            [UiTextKey.AudioShowCurrentTrackInLibraryAccessibleName] =
                "Show the current track in the formal library",
            [UiTextKey.AudioOpeningCurrentTrackInLibrary] =
                "Opening the current track in the formal library.",
            [UiTextKey.AudioCurrentTrackShownInLibrary] =
                "The current track is selected in the formal library. "
                + "Playback was not changed.",
            [UiTextKey.AudioCurrentTrackLibraryUnavailable] =
                "The current track is no longer available in this space's "
                + "formal library.",
            [UiTextKey.AudioCurrentTrackLibraryShuttingDown] =
                "TraceFold is shutting down; the formal library was not opened.",
            [UiTextKey.AudioCurrentTrackLibraryFailed] =
                "The current track could not be shown in the formal library.",
            [UiTextKey.AudioShowQueueEntryInLibrary] =
                "Show in library",
            [UiTextKey.AudioShowQueueEntryInLibraryFormat] =
                "Show {0} in the formal library; entry {1}",
            [UiTextKey.AudioOpeningQueueEntryInLibrary] =
                "Opening the selected queue entry in the formal library.",
            [UiTextKey.AudioQueueEntryShownInLibrary] =
                "The queue entry is selected in the formal library. "
                + "The current track and playback state were not changed.",
            [UiTextKey.AudioQueueEntryLibraryUnavailable] =
                "The selected queue entry is no longer available in this "
                + "space's formal library.",
            [UiTextKey.AudioQueueEntryLibraryShuttingDown] =
                "TraceFold is shutting down; the formal library was not opened.",
            [UiTextKey.AudioQueueEntryLibraryFailed] =
                "The selected queue entry could not be shown in the formal library.",
            [UiTextKey.AudioQueueEntryLibrarySuperseded] =
                "The queue entry changed before the formal library could show it.",
            [UiTextKey.AudioVolumeFormat] = "Volume {0:0}%",
            [UiTextKey.AudioVolumeMutedFormat] =
                "Muted · volume {0:0}%",
            [UiTextKey.AudioMute] = "Mute",
            [UiTextKey.AudioUnmute] = "Unmute",
            [UiTextKey.AudioVolumeChangeFailed] =
                "The player volume could not be changed. "
                + "If the actual state is uncertain, the player is kept muted.",
            [UiTextKey.AudioPlaybackRateAccessibleFormat] =
                "Playback speed: {0}",
            [UiTextKey.AudioPlaybackRateMenuTitle] =
                "Playback speed",
            [UiTextKey.AudioPlaybackRateHelpFormat] =
                "Choose this window's current audio playback speed {0}; "
                + "system and other windows are not changed.",
            [UiTextKey.AudioPlaybackRateUnavailable] =
                "Audio playback speed is unavailable in this build.",
            [UiTextKey.AudioPlaybackRateUnsupported] =
                "This player does not support playback-speed changes.",
            [UiTextKey.AudioPlaybackRateUnprepared] =
                "Playback speed is unavailable until the current audio "
                + "is prepared and ready to control.",
            [UiTextKey.AudioPlaybackRateChangeFailed] =
                "The selected playback speed could not be applied. "
                + "The button continues to show the player's confirmed "
                + "actual speed.",
            [UiTextKey.AudioQueueLimitedFormat] =
                "The playback queue shows {0} of {1} visible audio tracks "
                + "(capacity {2}); it includes and prioritizes the selected track "
                + "and the tracks after it.",
            [UiTextKey.AudioMoveUp] = "Move up",
            [UiTextKey.AudioMoveDown] = "Move down",
            [UiTextKey.AudioQueueMovedToPositionFormat] =
                "Moved {0} to position {1} in the visible queue.",
            [UiTextKey.AudioQueueMovedToStartFormat] =
                "Moved {0} to the front of the visible queue.",
            [UiTextKey.AudioQueueMovedToEndFormat] =
                "Moved {0} to the end of the visible queue.",
            [UiTextKey.AudioQueueAlreadyAtStart] =
                "The entry is already at the front of the visible queue.",
            [UiTextKey.AudioQueueAlreadyAtEnd] =
                "The entry is already at the end of the visible queue.",
            [UiTextKey.AudioQueueMoveUnavailable] =
                "The queue entry was not moved because the queue or session changed.",
            [UiTextKey.AudioQueueMoveShuffleNotice] =
                "The current shuffled playback order was left unchanged.",
            [UiTextKey.AudioRemove] = "Remove from queue",
            [UiTextKey.AudioMoveUpFormat] = "Move {0} up",
            [UiTextKey.AudioMoveDownFormat] = "Move {0} down",
            [UiTextKey.AudioMoveToStartFormat] =
                "Move {0} to the front of the queue; entry {1}",
            [UiTextKey.AudioMoveToEndFormat] =
                "Move {0} to the end of the queue; entry {1}",
            [UiTextKey.AudioRemoveFormat] = "Remove {0} from the queue",
            [UiTextKey.AudioUnknownTrack] = "Unknown audio track",
            [UiTextKey.AudioUnknownArtistAlbum] = "Artist and album unknown",
            [UiTextKey.AudioMetadataUnknown] = "Unknown",
            [UiTextKey.AudioStateUnknown] = "Unknown",
            [UiTextKey.AudioStateStopped] = "Stopped",
            [UiTextKey.AudioStatePaused] = "Paused",
            [UiTextKey.AudioStateBuffering] = "Buffering",
            [UiTextKey.AudioStatePlaying] = "Playing",
            [UiTextKey.AudioStateEnded] = "Ended",
            [UiTextKey.AudioStateClosed] = "Closed",
            [UiTextKey.AudioCodecUnavailable] =
                "The codec required for this audio file is unavailable.",
            [UiTextKey.AudioUnsupported] =
                "This audio format is not supported.",
            [UiTextKey.AudioSourceUnavailable] =
                "The audio source is unavailable.",
            [UiTextKey.AudioSourceChanged] =
                "The audio source changed. Refresh the library and try again.",
            [UiTextKey.AudioRestoreUnmapped] =
                "This queue entry came from restored content that is not mapped "
                + "to the current space. Remove it before continuing.",
            [UiTextKey.AudioReleaseUnknown] =
                "Audio playback did not release cleanly. Close the app and try again.",
            [UiTextKey.AudioPlaybackFailed] = "Audio playback failed.",
            [UiTextKey.AudioSeekUnavailable] =
                "The requested playback position is unavailable.",
            [UiTextKey.AudioSeekBackward10Button] = "-10 sec",
            [UiTextKey.AudioSeekForward10Button] = "+10 sec",
            [UiTextKey.AudioSeekBackward10Label] = "Go back 10 seconds",
            [UiTextKey.AudioSeekForward10Label] = "Go forward 10 seconds",
            [UiTextKey.AudioSeekRelativeUnavailable] =
                "Unavailable until a prepared audio track is ready to control.",
            [UiTextKey.AudioSeekRelativeStateUnavailable] =
                "Available only while the current track is playing or paused.",
            [UiTextKey.AudioSeekRelativePositionUnavailable] =
                "Unavailable until the actual playback position and duration are known.",
            [UiTextKey.AudioSeekRelativeScrubActiveHelp] =
                "Unavailable while the position slider is being adjusted; finish or cancel the adjustment and try again.",
            [UiTextKey.AudioSeekBackward10Help] =
                "Move back 10 seconds without changing play or pause.",
            [UiTextKey.AudioSeekForward10Help] =
                "Move forward 10 seconds without changing play or pause.",
            [UiTextKey.AudioSeekBackward10AtStartHelp] =
                "Unavailable at the beginning of the track.",
            [UiTextKey.AudioSeekForward10NearEndHelp] =
                "Unavailable with 10 seconds or less remaining; use the position slider instead.",
            [UiTextKey.AudioMiniPlayerDurationModeName] =
                "Switch track time display",
            [UiTextKey.AudioMiniPlayerDurationModeTotalFormat] =
                "The right-side time currently shows total duration {0}. Activate to switch to remaining time.",
            [UiTextKey.AudioMiniPlayerDurationModeRemainingFormat] =
                "The right-side time currently shows {0}. Activate to switch to total time.",
            [UiTextKey.AudioMiniPlayerRemainingFormat] =
                "Remaining {0}",
            [UiTextKey.AudioPersistenceUnavailable] =
                "Audio queue persistence is unavailable in this space.",
            [UiTextKey.AudioPersistenceConflict] =
                "The audio queue changed elsewhere. Refresh and try again.",
            [UiTextKey.AudioPersistenceFailed] =
                "The audio queue could not be saved.",
            [UiTextKey.AudioProviderUnavailable] =
                "Audio playback is unavailable in this build.",
            [UiTextKey.AudioSystemControlsUnavailable] =
                "System media controls are unavailable. Playback in TraceFold remains available.",
            [UiTextKey.AudioOperationCancelled] =
                "The audio operation was cancelled.",
            [UiTextKey.AudioOperationFailed] =
                "The audio operation did not complete.",
            [UiTextKey.AudioRepeatFormat] = "Repeat: {0}",
            [UiTextKey.AudioRepeatOff] = "Off",
            [UiTextKey.AudioRepeatOne] = "One",
            [UiTextKey.AudioRepeatAll] = "All",
            [UiTextKey.AudioShuffleOn] = "Shuffle: On",
            [UiTextKey.AudioShuffleOff] = "Shuffle: Off",
            [UiTextKey.LibraryMediaKindAudio] = "Audio",
            [UiTextKey.LibraryMediaKindSoftware] = "Software",
            [UiTextKey.SearchHostChanged] =
                "The connection to this space changed. Check the current space and search again.",
            [UiTextKey.SearchPrompt] =
                "Enter a query, then press Enter or choose Search.",
            [UiTextKey.SearchCompletedFormat] =
                "Showing listable results for \"{0}\" in the current space.",
            [UiTextKey.SearchSubmittedScopeNames] =
                "Search scope: names",
            [UiTextKey.SearchSubmittedScopeMusicTags] =
                "Search scope: names and music tags",
            [UiTextKey.SearchResultMusicTitleFormat] =
                "Song title: {0}",
            [UiTextKey.SearchScopedUnsupported] =
                "This search entry does not support music tags; no tag-scoped result was shown.",
            [UiTextKey.SearchPartiallyFailed] =
                "Some result groups failed; successful groups remain available.",
            [UiTextKey.SearchFailed] =
                "Search failed. Try again later.",
            [UiTextKey.SearchTextTooLong] =
                "The search text is too long.",
            [UiTextKey.SearchTextInvalid] =
                "The search text contains unsupported characters.",
            [UiTextKey.SearchGroupLibraryTitle] =
                "Media library (currently listable items)",
            [UiTextKey.SearchGroupLibraryDescription] =
                "Items currently listed by the library; this does not prove "
                + "that the file is accessible.",
            [UiTextKey.SearchGroupInboxTitle] = "Inbox",
            [UiTextKey.SearchGroupInboxDescription] =
                "Inbox items in the current space.",
            [UiTextKey.SearchGroupAuthorsTitle] = "Authors",
            [UiTextKey.SearchGroupAuthorsDescription] =
                "Author terms in the current space.",
            [UiTextKey.SearchGroupSeriesTitle] = "Series",
            [UiTextKey.SearchGroupSeriesDescription] =
                "Series terms in the current space.",
            [UiTextKey.SearchGroupTagsTitle] = "Tags",
            [UiTextKey.SearchGroupTagsDescription] =
                "Content tags in the current space.",
            [UiTextKey.SearchGroupUnknownTitle] = "Unknown result group",
            [UiTextKey.SearchGroupUnknownDescription] =
                "This result group is not recognized.",
            [UiTextKey.SearchGroupNoMatches] = "No matching items.",
            [UiTextKey.SearchGroupFailedFormat] =
                "This group could not be searched ({0}).",
            [UiTextKey.SearchGroupHasMore] =
                "Only the first results are shown. Open the matching page for more.",
            [UiTextKey.SearchLibraryItemDetailFormat] =
                "{0} · list state: {1}",
            [UiTextKey.SearchInboxItemDetailFormat] =
                "Media: {0} · Inbox state: {1}",
            [UiTextKey.SearchLibraryActualFileFormat] =
                "Actual file: {0}",
            [UiTextKey.SearchLibraryActualNameFormat] =
                "Actual name: {0}",
            [UiTextKey.SearchLibraryActualFolderFormat] =
                "Actual folder: {0}",
            [UiTextKey.SearchLibrarySoftwarePackageFormat] =
                "Software package: {0}",
            [UiTextKey.SearchInboxActualNameFormat] =
                "Actual name: {0}",
            [UiTextKey.SearchActualNameNotRecorded] =
                "Actual name not recorded",
            [UiTextKey.SearchResultActionLibrary] =
                "Action: locate in the Media library",
            [UiTextKey.SearchResultActionInbox] =
                "Action: locate in the Inbox",
            [UiTextKey.SearchResultActionTaxonomy] =
                "Action: locate in taxonomy",
            [UiTextKey.SearchResultActionViewLibraryFiles] =
                "View linked files",
            [UiTextKey.SearchResultRelatedFilesAccessibleNameFormat] =
                "View library files linked to {0} “{1}”",
            [UiTextKey.SearchTaxonomyItemDetailFormat] =
                "Term type: {0} · references: {1}",
            [UiTextKey.SearchTaxonomyKindUnknown] = "Unknown term type",
            [UiTextKey.SearchNavigationMissing] =
                "The result is no longer present in the current list.",
            [UiTextKey.SearchNavigationFailed] =
                "The selected result could not be opened.",
            [UiTextKey.SearchNavigationShuttingDown] =
                "TraceFold is shutting down; the result was not opened.",
            [UiTextKey.SearchNavigationMetadataFailed] =
                "Unsaved metadata could not be saved, so navigation was stopped.",
            [UiTextKey.SearchUnavailableBeforeReady] =
                "Search is available after the current space is ready.",
            [UiTextKey.SearchResultAccessibleNameSeparator] = ", ",
            [UiTextKey.ActivityHeading] = "Current activity",
            [UiTextKey.ActivityDescription] =
                "Review recent Inbox activity in the current space and "
                + "explicitly load persisted processing history for the "
                + "current Host.",
            [UiTextKey.ActivityRefresh] = "Refresh",
            [UiTextKey.ActivityPrompt] =
                "Refresh to load current activity.",
            [UiTextKey.ActivityUnavailableBeforeReady] =
                "Current activity is available after the current space is ready.",
            [UiTextKey.ActivityUnavailableDuringClosing] =
                "TraceFold is closing; current activity cannot be refreshed.",
            [UiTextKey.ActivityLoading] = "Loading current activity...",
            [UiTextKey.ActivityLoadedFormat] =
                "Loaded {0} current activity rows.",
            [UiTextKey.ActivityPartiallyFailed] =
                "Some current activity sources failed; unavailable values "
                + "remain unknown.",
            [UiTextKey.ActivityFailed] =
                "Current activity could not be read.",
            [UiTextKey.ActivitySummaryUnknown] =
                "Background work summary: Unknown.",
            [UiTextKey.ActivitySummaryCountsFormat] =
                "Background work: {0} queued, {1} running, "
                + "{2} interrupted, {3} failed, {4} recovery pending.",
            [UiTextKey.ActivityCoverageAll] =
                "All Inbox items returned by the current card query were "
                + "considered. The background summary has a wider, non-atomic scope.",
            [UiTextKey.ActivityCoverageMore] =
                "Only the first Inbox items were inspected; more items exist.",
            [UiTextKey.ActivityCoverageUnknown] =
                "Inbox coverage is unknown.",
            [UiTextKey.ActivityRowsEmpty] =
                "No current activity rows were returned. This does not prove "
                + "that all background work is idle.",
            [UiTextKey.ActivityIssueFormat] =
                "{0} (Inbox: {1})",
            [UiTextKey.ActivityUnknownValue] = "Unknown",
            [UiTextKey.ActivityTaskFormat] = "{0} ID: {1}",
            [UiTextKey.ActivityTaskUnknown] =
                "Task ID: not confirmed by this query",
            [UiTextKey.ActivityObservationFormat] = "Observation: {0}",
            [UiTextKey.ActivityInboxFactsFormat] =
                "Inbox: {0} · metadata v{1} · {2}",
            [UiTextKey.ActivityStateFormat] = "Activity state: {0}",
            [UiTextKey.ActivityProgressFormat] = "Progress: {0}%",
            [UiTextKey.ActivityProgressUnknown] = "Progress: Unknown",
            [UiTextKey.ActivityOpenInbox] = "Open Inbox details",
            [UiTextKey.ActivityRowAccessibleNameFormat] =
                "{0}; {1}; {2}; {3}",
            [UiTextKey.ActivityKindProcessing] = "Processing",
            [UiTextKey.ActivityKindIngestRecovery] = "Ingest recovery",
            [UiTextKey.ActivityKindUnknown] = "Unknown task kind",
            [UiTextKey.ActivityStateQueued] = "Queued",
            [UiTextKey.ActivityStateRunning] = "Running",
            [UiTextKey.ActivityStateInterrupted] = "Interrupted",
            [UiTextKey.ActivityStateFailed] = "Failed",
            [UiTextKey.ActivityStateRecoveryBlocked] =
                "Recovery blocked",
            [UiTextKey.ActivityStateCleanupPending] =
                "Cleanup pending",
            [UiTextKey.ActivityStateUnknown] = "Unknown",
            [UiTextKey.ActivityStateSucceeded] = "Succeeded",
            [UiTextKey.ActivityStateCancelled] = "Cancelled",
            [UiTextKey.ActivityHistoryHeading] = "Processing history",
            [UiTextKey.ActivityHistoryDescription] =
                "Explicitly load persisted processing attempts from the "
                + "current Host. A row with a nonempty stored Inbox ID can "
                + "open that item by exact identity, and a succeeded row with "
                + "a valid stored output can reveal that file in File "
                + "Explorer. The page does not retry processing or play the "
                + "output.",
            [UiTextKey.ActivityHistoryRefresh] = "Load history",
            [UiTextKey.ActivityHistoryLoadMore] = "Load next page",
            [UiTextKey.ActivityHistoryPrompt] =
                "Load processing history when needed.",
            [UiTextKey.ActivityHistoryJobLookupLabel] =
                "Processing job ID",
            [UiTextKey.ActivityHistoryJobLookupPlaceholder] =
                "Enter the complete job ID",
            [UiTextKey.ActivityHistoryJobLookupAction] =
                "Find job",
            [UiTextKey.ActivityHistoryJobLookupPrompt] =
                "Look up one persisted processing job by its exact ID.",
            [UiTextKey.ActivityHistoryJobLookupLoading] =
                "Looking up the processing job...",
            [UiTextKey.ActivityHistoryJobLookupInvalid] =
                "Enter a complete job ID such as 00000000-0000-0000-0000-000000000000.",
            [UiTextKey.ActivityHistoryJobLookupNotFound] =
                "No processing job with that ID exists in the current space.",
            [UiTextKey.ActivityHistoryJobLookupFound] =
                "Processing job found.",
            [UiTextKey.ActivityHistoryJobLookupFailed] =
                "The processing job could not be read.",
            [UiTextKey.ActivityHistoryLoading] =
                "Loading processing history...",
            [UiTextKey.ActivityHistoryLoadingMore] =
                "Loading the next processing-history page...",
            [UiTextKey.ActivityHistoryLoadedFormat] =
                "{0} processing-history rows loaded.",
            [UiTextKey.ActivityHistoryFailed] =
                "Processing history could not be loaded.",
            [UiTextKey.ActivityHistoryUnavailable] =
                "Processing history is unavailable for the current Host.",
            [UiTextKey.ActivityHistoryUnavailableBeforeReady] =
                "Processing history is available after the current Host is ready.",
            [UiTextKey.ActivityHistoryUnavailableDuringClosing] =
                "TraceFold is closing; processing history cannot be loaded.",
            [UiTextKey.ActivityHistoryRowsEmpty] =
                "No persisted processing attempts were returned for this page.",
            [UiTextKey.ActivityHistoryCoverageMore] =
                "More persisted processing attempts may be available.",
            [UiTextKey.ActivityHistoryCoverageEnd] =
                "No more persisted processing attempts are available in this live page sequence.",
            [UiTextKey.ActivityHistoryCoveragePartial] =
                "This page contains partial or unknown stored observations.",
            [UiTextKey.ActivityHistoryIssueFormat] = "{0} ({1})",
            [UiTextKey.ActivityHistoryJobFormat] = "Job: {0}",
            [UiTextKey.ActivityHistoryJobUnknownFormat] =
                "Job identity unknown; stored identity: {0}",
            [UiTextKey.ActivityHistoryInboxFormat] =
                "Inbox item: {0}",
            [UiTextKey.ActivityHistoryInboxUnknown] =
                "Inbox item: display name unavailable",
            [UiTextKey.ActivityHistoryOpenInbox] =
                "Open linked Inbox item",
            [UiTextKey.ActivityHistoryOpenInboxAccessibleNameFormat] =
                "{0}; {1}; {2}",
            [UiTextKey.ActivityHistoryOpenOutput] =
                "Show output in File Explorer",
            [UiTextKey.ActivityHistoryOpenOutputAccessibleNameFormat] =
                "{0}; {1}; {2}",
            [UiTextKey.ActivityHistoryRetry] =
                "Retry preprocessing",
            [UiTextKey.ActivityHistoryRetryAccessibleNameFormat] =
                "{0}; {1}; {2}",
            [UiTextKey.ActivityHistoryViewInboxHistory] =
                "View Inbox item history",
            [UiTextKey.ActivityHistoryViewInboxHistoryAccessibleNameFormat] =
                "{0}; {1}",
            [UiTextKey.ActivityHistoryInboxItemHeading] =
                "Processing history for this Inbox item (attempt number descending)",
            [UiTextKey.ActivityHistoryInboxItemHeadingFormat] =
                "Processing history for this Inbox item (attempt number descending, up to {0})",
            [UiTextKey.ActivityHistoryInboxItemLoading] =
                "Loading processing history for this Inbox item...",
            [UiTextKey.ActivityHistoryInboxItemEmpty] =
                "No persisted processing attempts were found for this Inbox item.",
            [UiTextKey.ActivityHistoryInboxItemFailed] =
                "Processing history for this Inbox item could not be read.",
            [UiTextKey.ActivityHistoryInboxItemFoundFormat] =
                "{0} processing attempts found for this Inbox item.",
            [UiTextKey.ActivityHistoryInboxItemLimitedFormat] =
                "Showing up to {0} processing attempts in descending attempt-number order; more may exist.",
            [UiTextKey.ActivityHistoryInboxItemLoadMore] =
                "Load earlier records",
            [UiTextKey.ActivityHistoryInboxItemLoadingMore] =
                "Loading earlier processing history for this Inbox item...",
            [UiTextKey.ActivityHistoryInboxItemNoOlder] =
                "No earlier persisted processing attempts remain for this Inbox item.",
            [UiTextKey.ActivityHistoryInboxItemLoadedMoreFormat] =
                "{0} processing attempts are now loaded for this Inbox item.",
            [UiTextKey.ActivityHistoryInboxItemLoadedMoreLimitedFormat] =
                "{0} processing attempts are now loaded in descending attempt-number order; more may exist.",
            [UiTextKey.ActivityHistoryInboxItemLoadMoreFailed] =
                "Earlier processing history for this Inbox item could not be read. The displayed records were kept.",
            [UiTextKey.ActivityHistoryInboxItemContinuationUnavailable] =
                "More records may exist, but the stored attempt key cannot be continued safely. The displayed page is partial.",
            [UiTextKey.ActivityHistoryRetryWorking] =
                "Retrying preprocessing...",
            [UiTextKey.ActivityHistoryRetryUnavailable] =
                "This processing attempt changed or already has a newer attempt. Reload processing history and try again.",
            [UiTextKey.ActivityHistoryRetryRefreshFailed] =
                "The retry was accepted, but processing history could not be refreshed.",
            [UiTextKey.ActivityHistoryRetryFailed] =
                "The preprocessing retry could not be completed.",
            [UiTextKey.ActivityHistoryLookupRetryQueuedFormat] =
                "Retry submitted for attempt {0}; new job: {1}.",
            [UiTextKey.ActivityHistoryLookupRetryActiveFormat] =
                "Another processing job is already active: {0}; no new attempt was created.",
            [UiTextKey.ActivityHistoryLookupNewRetryJobActionFormat] =
                "Open the new job created by this retry: {0}",
            [UiTextKey.ActivityHistoryLookupNewRetryJobUnavailable] =
                "The new job no longer matches the expected Inbox item and attempt.",
            [UiTextKey.ActivityHistoryOutputHandoffAccepted] =
                "File Explorer accepted the request to open the output folder and select the file.",
            [UiTextKey.ActivityHistoryOutputOpenUnavailable] =
                "The current Host could not confirm an available output location.",
            [UiTextKey.ActivityHistoryOutputOpenStale] =
                "The output or task record changed. Reload processing history and try again.",
            [UiTextKey.ActivityHistoryOutputOpenRejected] =
                "The output action was rejected because the page, window, Host or resolved output identity is no longer current.",
            [UiTextKey.ActivityHistoryOutputOpenFailed] =
                "The output location action could not be completed.",
            [UiTextKey.ActivityHistoryAttemptFormat] =
                "Attempt {0} · {1}",
            [UiTextKey.ActivityHistoryEnqueuedFormat] =
                "Enqueued: {0}",
            [UiTextKey.ActivityHistoryEnqueuedUnknown] =
                "Enqueue time: Unknown",
            [UiTextKey.ActivityHistoryTimingFormat] =
                "Started: {0} · Finished: {1}",
            [UiTextKey.ActivityHistoryStepFormat] =
                "Step: {0}",
            [UiTextKey.ActivityHistoryOutputFormat] =
                "Stored output: {0} · {1:N0} bytes · SHA-256 {2}",
            [UiTextKey.ActivityHistoryOutputUnknown] =
                "Stored output metadata: Not present",
            [UiTextKey.ActivityHistoryOutputUnconfirmed] =
                "Stored output metadata: Unknown or invalid",
            [UiTextKey.ActivityHistoryOutputValid] =
                "Stored output marker: valid.",
            [UiTextKey.ActivityHistoryOutputSuperseded] =
                "Stored output marker: superseded or invalid.",
            [UiTextKey.ActivityHistoryRowIssueFormat] =
                "Stored row issue: {0}",
            [UiTextKey.ActivityHistoryRowAccessibleNameFormat] =
                "{0}; {1}; {2}; {3}",
            [UiTextKey.ActivityHistoryPageInvalid] =
                "The next history page overlapped or moved backwards. Existing rows were kept and paging stopped.",
            [UiTextKey.ActivityNavigationMissing] =
                "The Inbox item is no longer present in the current list.",
            [UiTextKey.ActivityNavigationFailed] =
                "The Inbox item could not be opened.",
            [UiTextKey.ActivityNavigationShuttingDown] =
                "TraceFold is shutting down; the Inbox item was not opened.",
            [UiTextKey.ActivityNavigationMetadataFailed] =
                "Unsaved metadata could not be saved, so navigation was stopped.",
            [UiTextKey.ActivitySoftwareImportsHeading] = "Recent software package imports",
            [UiTextKey.ActivitySoftwareImportsDescription] =
                "Explicitly view software package import results in the current space, 20 rows at a "
                + "time. Refresh starts again from the newest rows. This read-only view does not retry, "
                + "delete, restore, or launch software.",
            [UiTextKey.ActivitySoftwareImportsRefresh] = "View/refresh recent imports",
            [UiTextKey.ActivitySoftwareImportsLoadMore] = "Load older import records",
            [UiTextKey.ActivitySoftwareImportsPrompt] =
                "Explicitly view recent software package import results when needed.",
            [UiTextKey.ActivitySoftwareImportsLoading] =
                "Reading recent software package import results…",
            [UiTextKey.ActivitySoftwareImportsLoadingOlder] =
                "Reading older software package import results…",
            [UiTextKey.ActivitySoftwareImportsLoadedFormat] =
                "Showing {0} loaded software package import result(s).",
            [UiTextKey.ActivitySoftwareImportsFailed] =
                "Could not read software package import results. The read error is not treated as an "
                + "import failure.",
            [UiTextKey.ActivitySoftwareImportsLoadOlderFailed] =
                "Could not read older software package imports. The loaded rows and continuation "
                + "position are unchanged; retry when ready.",
            [UiTextKey.ActivitySoftwareImportsUnavailable] =
                "Software package import results are unavailable on this host.",
            [UiTextKey.ActivitySoftwareImportsUnavailableBeforeReady] =
                "Software package import results are available after the current space is ready.",
            [UiTextKey.ActivitySoftwareImportsUnavailableDuringClosing] =
                "TraceFold is closing; software package import results cannot be read.",
            [UiTextKey.ActivitySoftwareImportsRowsEmpty] =
                "There are no visible software package import records in the current space.",
            [UiTextKey.ActivitySoftwareImportsCoverageMore] =
                "{0} import records are loaded; older records are available. Refresh starts again from "
                + "the newest rows.",
            [UiTextKey.ActivitySoftwareImportsCoverageEnd] =
                "All currently observable software package import records are shown.",
            [UiTextKey.ActivitySoftwareImportsOperationFormat] = "Import operation: {0}",
            [UiTextKey.ActivitySoftwareImportsOperationUnknownFormat] =
                "Import operation: unconfirmed (stored value {0})",
            [UiTextKey.ActivitySoftwareImportsCreatedFormat] = "Started: {0}",
            [UiTextKey.ActivitySoftwareImportsCommittedFormat] = "Committed: {0}",
            [UiTextKey.ActivitySoftwareImportsTimeUnknown] = "Started: unconfirmed",
            [UiTextKey.ActivitySoftwareImportsNameFormat] = "Registered name: {0}",
            [UiTextKey.ActivitySoftwareImportsNameUnknown] = "Registered name: unavailable",
            [UiTextKey.ActivitySoftwareImportsStateCommittedConfirmed] = "Imported and confirmed",
            [UiTextKey.ActivitySoftwareImportsStateNonTerminal] = "No confirmed import result yet",
            [UiTextKey.ActivitySoftwareImportsStateBlocked] = "Import blocked",
            [UiTextKey.ActivitySoftwareImportsStateUnconfirmed] = "Import result unconfirmed",
            [UiTextKey.ActivitySoftwareImportsIssueFormat] = "Read observation: {0}",
            [UiTextKey.ActivitySoftwareImportsRowAccessibleNameFormat] =
                "Software package import, {0}, {1}, {2}",
            [UiTextKey.ActivitySoftwareImportsOpenLibrary] =
                "Open this software package in the library",
            [UiTextKey
                .ActivitySoftwareImportsOpenLibraryAccessibleNameFormat] =
                "{0}; {1}; {2}",
            [UiTextKey.ActivitySoftwareImportsNavigationUnavailable] =
                "This software package is no longer available to view in the current library.",
            [UiTextKey.ActivitySoftwareImportsNavigationShuttingDown] =
                "TraceFold is shutting down; the software package was not opened.",
            [UiTextKey.ActivitySoftwareImportsNavigationFailed] =
                "The software package could not be opened in the library.",
            [UiTextKey
                .ActivitySoftwareImportsNavigationMetadataFailed] =
                "Unsaved metadata could not be saved, so the software package was not opened.",
            [UiTextKey.ActivitySoftwareImportsCleanupKept] =
                "Source handling: no cleanup decision is recorded; the source remains kept by default.",
            [UiTextKey.ActivitySoftwareImportsCleanupDeclined] =
                "Source handling: a persisted decision records that the source is kept.",
            [UiTextKey.ActivitySoftwareImportsCleanupCompleted] =
                "Source handling: cleanup was recorded as completed. No current file-system check was performed.",
            [UiTextKey.ActivitySoftwareImportsCleanupFailed] =
                "Source handling: cleanup was recorded as failed. No current file-system check was performed.",
            [UiTextKey.ActivitySoftwareImportsCleanupUnknown] =
                "Source handling: the persisted cleanup state is unknown.",
            [UiTextKey.ActivitySoftwareImportsCleanupZipNotApplicable] =
                "Source handling: cleanup is not applicable to a ZIP package. No cleanup decision was recorded.",
            [UiTextKey.ActivitySoftwareImportLookupLabel] =
                "Software import operation ID",
            [UiTextKey.ActivitySoftwareImportLookupPlaceholder] =
                "Paste one operation UUID",
            [UiTextKey.ActivitySoftwareImportLookupAction] =
                "Look up operation",
            [UiTextKey.ActivitySoftwareImportLookupPrompt] =
                "Enter one software import operation ID to find its persisted history result.",
            [UiTextKey.ActivitySoftwareImportLookupLoading] =
                "Reading that software import operation...",
            [UiTextKey.ActivitySoftwareImportLookupInvalid] =
                "Enter one valid nonempty import-operation UUID.",
            [UiTextKey.ActivitySoftwareImportLookupNotFound] =
                "No software import operation with that ID exists in the current space.",
            [UiTextKey.ActivitySoftwareImportLookupFound] =
                "The exact software import operation was found.",
            [UiTextKey.ActivitySoftwareImportLookupFailed] =
                "The software import operation could not be read. The read error is not treated as an import failure.",
            [UiTextKey
                .ActivitySoftwareImportLookupUnavailableBeforeReady] =
                "Software import operations can be looked up after the current space is ready.",
            [UiTextKey
                .ActivitySoftwareImportLookupUnavailableDuringClosing] =
                "TraceFold is closing; software import operations cannot be looked up.",
            [UiTextKey.StorageUsageHeading] = "Current space storage",
            [UiTextKey.StorageUsageDescription] =
                "Read logical directory and file metadata for the current "
                + "space. Values are not physical allocation, reclaimable "
                + "space, or an atomic snapshot. Shared or nested paths remain "
                + "separate and are never added into a total.",
            [UiTextKey.StorageUsageRefresh] = "Refresh storage usage",
            [UiTextKey.StorageUsagePrompt] =
                "Refresh to inspect current storage usage.",
            [UiTextKey.StorageUsageLoading] =
                "Inspecting current storage usage...",
            [UiTextKey.StorageUsageComplete] =
                "Current storage usage refreshed.",
            [UiTextKey.StorageUsagePartial] =
                "Current storage usage is partial; incomplete values remain visible.",
            [UiTextKey.StorageUsageFailed] =
                "Current storage usage could not be read.",
            [UiTextKey.StorageUsageClosing] =
                "TraceFold is closing; storage usage cannot be refreshed.",
            [UiTextKey.StorageUsageRefreshCanceled] =
                "The storage usage refresh was canceled; prior values were kept.",
            [UiTextKey.StorageUsageCancellationFailed] =
                "The storage usage refresh was canceled, but a cancellation "
                + "callback failed; prior values were kept.",
            [UiTextKey.StorageUsageRoleInbox] = "Inbox",
            [UiTextKey.StorageUsageRoleLibrary] = "Library",
            [UiTextKey.StorageUsageRoleWork] = "Work",
            [UiTextKey.StorageUsageRoleLogs] = "Logs",
            [UiTextKey.StorageUsageRoleSoftware] = "Software",
            [UiTextKey.StorageUsageRoleCache] = "Cache",
            [UiTextKey.StorageUsageRoleDatabase] = "Database",
            [UiTextKey.StorageUsageRoleDatabaseWal] = "Database WAL",
            [UiTextKey.StorageUsageRoleDatabaseShm] = "Database SHM",
            [UiTextKey.StorageUsageKindDirectory] = "Directory",
            [UiTextKey.StorageUsageKindFile] = "File",
            [UiTextKey.StorageUsageStatusComplete] = "Complete",
            [UiTextKey.StorageUsageStatusPartial] = "Partial",
            [UiTextKey.StorageUsageStatusMissing] = "Missing",
            [UiTextKey.StorageUsageStatusUnreadable] = "Unreadable",
            [UiTextKey.StorageUsageStatusNotConfigured] = "Not configured",
            [UiTextKey.StorageUsageStatusUnknown] = "Unknown",
            [UiTextKey.StorageUsageUnknownValue] = "Unknown",
            [UiTextKey.StorageUsagePathFormat] = "Path: {0}",
            [UiTextKey.StorageUsagePathUnknown] = "Path: Unknown",
            [UiTextKey.StorageUsageLogicalBytesFormat] =
                "Logical bytes: {0}",
            [UiTextKey.StorageUsageLogicalBytesUnknown] =
                "Logical bytes: Unknown",
            [UiTextKey.StorageUsageCountsFormat] =
                "Files: {0}; directories: {1}.",
            [UiTextKey.StorageUsageSkippedLinksFormat] =
                "Skipped links: {0}.",
            [UiTextKey.StorageUsageLimitsFormat] = "Budget reached: {0}.",
            [UiTextKey.StorageUsageLimitFileCount] = "file count",
            [UiTextKey.StorageUsageLimitDirectoryCount] =
                "directory count",
            [UiTextKey.StorageUsageLimitDepth] = "depth",
            [UiTextKey.StorageUsageLimitElapsed] = "elapsed time",
            [UiTextKey.StorageUsageRowAccessibleNameFormat] =
                "{0}; {1}; {2}; {3}; {4}",
            [UiTextKey.StorageUsageVolumesHeading] = "Volume capacity",
            [UiTextKey.StorageUsageVolumeCapacityFormat] =
                "Total capacity bytes: {0}",
            [UiTextKey.StorageUsageVolumeAvailableFormat] =
                "Available bytes: {0}",
            [UiTextKey.StorageUsageVolumeUnknown] = "Unknown",
            [UiTextKey.StorageUsageVolumeAccessibleNameFormat] =
                "{0}; {1}; {2}; {3}",
            [UiTextKey.StorageUsageOverlapsHeading] =
                "Shared or nested paths",
            [UiTextKey.StorageUsageOverlapFormat] =
                "{0} and {1}: {2}",
            [UiTextKey.StorageUsageOverlapSameTarget] =
                "same target",
            [UiTextKey.StorageUsageOverlapFirstContainsSecond] =
                "first contains second",
            [UiTextKey.StorageUsageOverlapSecondContainsFirst] =
                "second contains first",
            [UiTextKey.StorageUsageOverlapUnknown] =
                "relation unknown",
            [UiTextKey.StorageUsageIssuesHeading] = "Read issues",
            [UiTextKey.StorageUsageDeltaFormat] = "Delta since previous refresh: {0} bytes",
            [UiTextKey.StorageUsageIssueFormat] = "{0} ({1})",
            [UiTextKey.StorageUsageEmptyRows] =
                "No storage role rows were returned. This does not prove "
                + "that configured locations are empty or readable.",
            [UiTextKey.StorageUsageOpenFolder] = "Open folder",
            [UiTextKey.StorageUsageOpenFolderAccessibleNameFormat] =
                "Open folder for {0}",
            [UiTextKey.StorageUsageOpenFolderUnavailable] =
                "The folder is no longer available. Refresh storage usage and try again.",
            [UiTextKey.StorageUsageOpenFolderFailed] =
                "The folder could not be opened.",
            [UiTextKey.LibrarySavedViewsNameLabel] = "Saved view name",
            [UiTextKey.LibrarySavedViewsNamePlaceholder] =
                "Name this filter",
            [UiTextKey.LibrarySavedViewsNameFilterLabel] =
                "Find saved views by name",
            [UiTextKey.LibrarySavedViewsNameFilterPlaceholder] =
                "Enter part of a saved view name",
            [UiTextKey.LibrarySavedViewsClearNameFilter] =
                "Clear name search",
            [UiTextKey.LibrarySavedViewsVisibleCount] =
                "Visible and total saved views",
            [UiTextKey.LibrarySavedViewsVisibleCountFormat] =
                "Showing {0} of {1}",
            [UiTextKey.LibrarySavedViewsNameFilterEmpty] =
                "No saved views in the current display scope match the name search.",
            [UiTextKey.LibrarySavedViewsUnavailable] =
                "Saved views are unavailable in this build.",
            [UiTextKey.LibrarySavedViewsLoaded] = "Saved views loaded.",
            [UiTextKey.LibrarySavedViewsSavedFormat] =
                "Saved view “{0}”.",
            [UiTextKey.LibrarySavedViewsDeletedFormat] =
                "Deleted saved view “{0}”.",
            [UiTextKey.LibrarySavedViewsAppliedFormat] =
                "Applied saved view “{0}”.",
            [UiTextKey.LibraryFilterAppliedRefreshFailed] =
                "The filter was applied, but the library refresh failed. "
                + "Try refreshing again.",
            [UiTextKey.LibraryFilterAppliedRefreshIncomplete] =
                "The filter was applied, but the library refresh "
                + "did not complete.",
            [UiTextKey.LibrarySavedViewsBlocked] =
                "The saved view cannot be used as stored.",
            [UiTextKey.LibrarySavedViewsNotFound] =
                "The saved view no longer exists.",
            [UiTextKey.LibrarySavedViewsVersionConflict] =
                "The saved view changed. Refresh and try again.",
            [UiTextKey.LibrarySavedViewsOnlyInapplicable] =
                "Only inapplicable",
            [UiTextKey.LibrarySavedViewsInapplicableCount] =
                "Inapplicable and total saved views",
            [UiTextKey.LibrarySavedViewsInapplicableCountFormat] =
                "Inapplicable {0} · Total {1}",
            [UiTextKey.LibrarySavedViewsInapplicableEmpty] =
                "No saved views in the current scope are inapplicable.",
            [UiTextKey.LibrarySavedViewsFailedFormat] =
                "Saved-view operation failed ({0}).",
            [UiTextKey.LibrarySavedViewsStateSupported] = "Ready",
            [UiTextKey.LibrarySavedViewsStateUnknownDefinitionVersion] =
                "Created by a newer version",
            [UiTextKey.LibrarySavedViewsStateInvalidDefinition] =
                "Invalid saved definition",
            [UiTextKey.LibrarySavedViewsStateMissingReferences] =
                "Required authors, series, or tags are missing",
            [UiTextKey.LibrarySavedViewsStateReferenceValidationFailed] =
                "Reference validation failed",
            [UiTextKey.LibrarySavedViewsActiveOnly] =
                "Save and update are available only while the Active "
                + "library view is selected.",
            [UiTextKey.LibrarySavedViewsPreviewHeading] =
                "Stored conditions",
            [UiTextKey.LibrarySavedViewsPreviewValueAutomationName] =
                "Stored conditions and sort for the selected saved view",
            [UiTextKey.LibrarySavedViewsPreviewNoAdditionalFilters] =
                "No additional filter conditions.",
            [UiTextKey.LibrarySavedViewsPreviewSearchFormat] =
                "Search: \"{0}\"",
            [UiTextKey.LibrarySavedViewsPreviewAuthorCountFormat] =
                "Authors: {0}",
            [UiTextKey.LibrarySavedViewsPreviewSeriesSpecified] =
                "specified",
            [UiTextKey.LibrarySavedViewsPreviewTagCountFormat] =
                "Tags: {0}",
            [UiTextKey.LibrarySavedViewsInvalidAuthorFormat] =
                "Missing or wrong-kind author: {0}",
            [UiTextKey.LibrarySavedViewsInvalidSeriesFormat] =
                "Missing or wrong-kind series: {0}",
            [UiTextKey.LibrarySavedViewsInvalidTagFormat] =
                "Missing or wrong-kind tag: {0}",
            [UiTextKey.LibrarySavedViewsInvalidReferenceAccessibleFormat] =
                "{0}. Validation detail: {1}.",
            [UiTextKey.LibrarySavedViewsReferenceRepairHelp] =
                "The current space confirms the selected references are missing or have the wrong kind. Removing one preserves every other stored condition; the view is not applied automatically.",
            [UiTextKey.LibrarySavedViewsReferenceRepairConfirmTitle] =
                "Remove invalid reference",
            [UiTextKey.LibrarySavedViewsReferenceRepairConfirmFormat] =
                "Remove “{1}” from saved view “{0}”? Other conditions will be preserved and revalidated.",
            [UiTextKey.LibrarySavedViewsReferencesConfirmFormat] =
                "Remove {1} confirmed invalid reference(s) from saved view “{0}”?\n\n{2}\n\nValid conditions will be preserved and revalidated. The view will not be applied automatically.",
            [UiTextKey.LibrarySavedViewsReferenceRepairConfirmPrimary] =
                "Remove reference",
            [UiTextKey.LibrarySavedViewsReferenceRepairConfirmCancel] =
                "Cancel",
            [UiTextKey.LibrarySavedViewsReferencesRemovedFormat] =
                "Removed {0} invalid reference(s) from “{1}”.",
            [UiTextKey.LibrarySavedViewsCommittedRefreshFailedFormat] =
                "{0} The saved-view list could not be reloaded. Use Refresh to try again before repairing another entry.",
            [UiTextKey.LibrarySavedViewsReferenceRemovedFormat] =
                "Removed {0} from saved view “{1}”.",
            [UiTextKey.LibrarySavedViewsReferenceInspectionLoading] =
                "Checking references in the current space…",
            [UiTextKey.LibrarySavedViewsReferenceNoLongerInvalid] =
                "No stored reference is currently confirmed invalid. No change was made.",
            [UiTextKey.LibrarySavedViewsPreviewSortFormat] =
                "Sort: {0}, {1}",
            [UiTextKey.LibrarySavedViewsSortCreatedAt] = "Created time",
            [UiTextKey.LibrarySavedViewsSortDisplayName] = "Display name",
            [UiTextKey.LibrarySavedViewsSortActualFilename] =
                "Actual filename",
            [UiTextKey.LibrarySavedViewsSortMediaKind] = "Media type",
            [UiTextKey.LibrarySavedViewsSortAscending] = "ascending",
            [UiTextKey.LibrarySavedViewsSortDescending] = "descending",
            [UiTextKey.ManagedMigrationHeading] = "Relocate current space",
            [UiTextKey.ManagedMigrationDescription] =
                "Move the current managed space to a new directory. The "
                + "operation shows a factual review before ownership transfer, "
                + "retains the source, and provides no automatic undo.",
            [UiTextKey.ManagedMigrationParentDirectoryLabel] =
                "Destination parent folder",
            [UiTextKey.ManagedMigrationParentDirectoryAccessibleName] =
                "Relocation destination parent folder",
            [UiTextKey.ManagedMigrationParentDirectoryPlaceholder] =
                "Enter or choose an existing absolute folder path",
            [UiTextKey.ManagedMigrationChooseParent] = "Choose…",
            [UiTextKey.ManagedMigrationChooseParentTitle] =
                "Choose the destination parent folder",
            [UiTextKey.ManagedMigrationDirectoryNameLabel] =
                "Destination folder name",
            [UiTextKey.ManagedMigrationDirectoryNamePlaceholder] =
                "New space folder name",
            [UiTextKey.ManagedMigrationRelocate] =
                "Review and relocate",
            [UiTextKey.ManagedMigrationManagedOnly] =
                "Relocation is available only for a managed current space.",
            [UiTextKey.ManagedMigrationPrompt] =
                "Choose a destination, then review the relocation.",
            [UiTextKey.ManagedMigrationFolderPickFailed] =
                "The destination parent folder could not be selected.",
            [UiTextKey.ManagedMigrationInProgress] =
                "The managed-space relocation is in progress.",
            [UiTextKey.ManagedMigrationCompleted] =
                "The managed-space relocation completed.",
            [UiTextKey.ManagedMigrationDeclined] =
                "The managed-space relocation was declined.",
            [UiTextKey.ManagedMigrationCancelled] =
                "The managed-space relocation was canceled.",
            [UiTextKey.ManagedMigrationFailed] =
                "The managed-space relocation did not complete.",
            [UiTextKey.ManagedMigrationMaintenanceInProgress] =
                "This space already has a relocation or maintenance operation in progress. Wait for it to finish, then try again.",
            [UiTextKey.ManagedMigrationOtherWriterPresent] =
                "Another TraceFold window still holds write access; it may be the first window opened. Close those windows normally, then try again.",
            [UiTextKey.ManagedMigrationOtherWriterPresentAfterSeal] =
                "Another TraceFold window acquired write access while maintenance was starting. Close the related windows normally, reopen this space, then try the relocation again.",
            [UiTextKey.ManagedMigrationSourceWriterUnavailable] =
                "The current window no longer holds exclusive write access to this space. Reopen the space, then try the relocation again.",
            [UiTextKey.ManagedMigrationPreflightUnavailable] =
                "The write-access state of this space could not be checked. Try again later.",
            [UiTextKey.ManagedMigrationFailureFormat] =
                "Failure: {0}; phase: {1}.",
            [UiTextKey.ManagedMigrationCleanupFailureCountFormat] =
                "Cleanup failures: {0}.",
            [UiTextKey.ManagedMigrationUnknownValue] = "Unknown",
            [UiTextKey.ManagedMigrationOutcomeFormat] = "Outcome: {0}",
            [UiTextKey.ManagedMigrationOwnershipFormat] =
                "Observed ownership: {0}",
            [UiTextKey.ManagedMigrationReceiptPathFormat] =
                "Source root: {0}{1}Target root: {2}",
            [UiTextKey.ManagedMigrationReceiptStateFormat] =
                "Source drained: {0}; source lease released: {1}; "
                + "source Host closed: {2}; target writers closed: {3}.",
            [UiTextKey.ManagedMigrationReceiptFinalizeFormat] =
                "Target activated: {0}; maintenance released: {1}; "
                + "journal finalized: {2}.",
            [UiTextKey.ManagedMigrationNoUndo] =
                "The retained source is not an automatic undo.",
            [UiTextKey.ManagedMigrationYes] = "Yes",
            [UiTextKey.ManagedMigrationNo] = "No",
            [UiTextKey.ManagedMigrationOutcomeCompleted] = "Completed",
            [UiTextKey.ManagedMigrationOutcomeDeclined] = "Declined",
            [UiTextKey.ManagedMigrationOwnershipOld] = "Old",
            [UiTextKey.ManagedMigrationOwnershipNew] = "New",
            [UiTextKey.ManagedMigrationOwnershipMissing] = "Missing",
            [UiTextKey.ManagedMigrationOwnershipUnknown] = "Unknown",
            [UiTextKey.ManagedMigrationReviewTitle] =
                "Review managed-space relocation",
            [UiTextKey.ManagedMigrationMaintenanceBeginTitle] =
                "Start managed-space maintenance",
            [UiTextKey.ManagedMigrationMaintenanceBeginMessageName] =
                "Start managed-space maintenance?",
            [UiTextKey.ManagedMigrationMaintenanceBeginMessage] =
                "This starts a private maintenance operation and may upgrade "
                + "the space registry to version 3. Older versions cannot "
                + "open the space while this format is active. The source "
                + "remains available and is not automatically deleted.",
            [UiTextKey.ManagedMigrationMaintenanceBeginConfirm] =
                "Start maintenance",
            [UiTextKey.ManagedMigrationMaintenanceBeginCancel] =
                "Cancel",
            [UiTextKey.ManagedMigrationMaintenanceNotStarted] =
                "Maintenance was not started.",
            [UiTextKey.ManagedMigrationRecoveryHeading] =
                "Interrupted migration recovery",
            [UiTextKey.ManagedMigrationRecoveryDescription] =
                "Discover registered migrations in the current account "
                + "namespace. Listing is read-only; selecting one starts a "
                + "fresh recovery check.",
            [UiTextKey.ManagedMigrationRecoveryRefresh] =
                "Refresh recoveries",
            [UiTextKey.ManagedMigrationRecoveryResume] =
                "Recover selected migration",
            [UiTextKey.ManagedMigrationRecoveryReady] =
                "Refresh to discover interrupted migrations.",
            [UiTextKey.ManagedMigrationRecoveryUnavailable] =
                "Recovery is unavailable in this build.",
            [UiTextKey.ManagedMigrationRecoveryLoading] =
                "Loading registered recoveries...",
            [UiTextKey.ManagedMigrationRecoveryNone] =
                "No registered migrations need recovery.",
            [UiTextKey.ManagedMigrationRecoveryListLoaded] =
                "Registered migrations loaded. Select one to recover.",
            [UiTextKey.ManagedMigrationRecoveryRunning] =
                "Validating the selected recovery...",
            [UiTextKey.ManagedMigrationRecoveryCompleted] =
                "Recovery completed.",
            [UiTextKey.ManagedMigrationRecoveryCancelled] =
                "The recovery request was canceled.",
            [UiTextKey.ManagedMigrationRecoveryFailed] =
                "Recovery did not complete.",
            [UiTextKey.ManagedMigrationRecoveryCandidateFormat] =
                "Space {0} · migration {1}",
            [UiTextKey.ManagedMigrationRecoveryFactsFormat] =
                "Ownership: {0}; checkpoint: {1}; registry generation: {2}; "
                + "registry SHA-256: {3}.",
            [UiTextKey.ManagedMigrationRecoveryRootsFormat] =
                "Source: {0}{1}Target: {2}",
            [UiTextKey.ManagedMigrationRecoveryBlocksFormat] =
                "Blocks: {0}",
            [UiTextKey.ManagedMigrationRecoveryNoBlocks] = "None",
            [UiTextKey.ManagedMigrationRecoveryOutcomeFormat] =
                "Recovery outcome: {0}",
            [UiTextKey.ManagedMigrationRecoveryEpochFormat] =
                "Recovery epoch: {0}",
            [UiTextKey.ManagedMigrationRecoveryCheckpointFormat] =
                "Checkpoint: {0}",
            [UiTextKey.ManagedMigrationRecoveryReleasedFormat] =
                "Recovery released: {0}; source activated: {1}.",
            [UiTextKey.ManagedMigrationRecoveryFailureFormat] =
                "Recovery failure: {0}; phase: {1}; checkpoint validated: "
                + "{2}; recovery released: {3}.",
            [UiTextKey.ManagedMigrationRecoveryReviewTitle] =
                "Review interrupted migration recovery",
            [UiTextKey.ManagedMigrationRecoveryReviewFactsName] =
                "Migration recovery facts",
            [UiTextKey.ManagedMigrationRecoveryReviewWarning] =
                "These are fresh read-only facts. Resume target or reopen "
                + "source creates a new Host; old tasks and audio are not "
                + "automatically replayed.",
            [UiTextKey.ManagedMigrationRecoveryResumeTarget] =
                "Resume target",
            [UiTextKey.ManagedMigrationRecoveryReopenSource] =
                "Reopen source",
            [UiTextKey.ManagedMigrationRecoveryLeavePending] =
                "Leave recovery pending",
            [UiTextKey.ManagedMigrationRecoveryOwnershipFormat] =
                "Ownership: {0}",
            [UiTextKey.ManagedMigrationRecoveryRegistryFormat] =
                "Registry generation: {0}; raw SHA-256: {1}",
            [UiTextKey.ManagedMigrationRecoveryInventoryFormat] =
                "Inventory SHA-256: {0}",
            [UiTextKey.ManagedMigrationRecoverySourceDatabaseFormat] =
                "Source database: {0} bytes; SHA-256: {1}",
            [UiTextKey.ManagedMigrationRecoveryTargetDatabaseFormat] =
                "Target database: {0} bytes; SHA-256: {1}",
            [UiTextKey.ManagedMigrationRecoveryMigrationsFormat] =
                "Applied migrations: {0}",
            [UiTextKey.ManagedMigrationRecoverySourceHostClosedFormat] =
                "Source Host closed: {0}",
            [UiTextKey.ManagedMigrationRecoveryPublicationUnknownFormat] =
                "Ownership publication unknown: {0}",
            [UiTextKey.ManagedMigrationReviewDialogName] =
                "Managed-space relocation review",
            [UiTextKey.ManagedMigrationReviewFactsName] =
                "Managed-space relocation review facts",
            [UiTextKey.ManagedMigrationReviewWarning] =
                "Confirm only after checking both roots, the database, the "
                + "inventory, and the registry facts. The source is retained; "
                + "this is not an undo promise.",
            [UiTextKey.ManagedMigrationReviewConfirm] = "Confirm relocation",
            [UiTextKey.ManagedMigrationReviewDecline] = "Decline",
            [UiTextKey.ManagedMigrationSourceReopenTitle] =
                "Reopen the source space",
            [UiTextKey.ManagedMigrationSourceReopenMessageName] =
                "Reopen the source space?",
            [UiTextKey.ManagedMigrationSourceReopenMessage] =
                "Migration {0} for space {1} was not applied. Source root: "
                + "{2}. The source Host is closed. Reopen the source space "
                + "in a new Host?",
            [UiTextKey.ManagedMigrationSourceReopenConfirm] =
                "Reopen source Host",
            [UiTextKey.ManagedMigrationSourceReopenCancel] =
                "Leave source Host closed",
            [UiTextKey.ManagedMigrationReviewIdFormat] =
                "Migration: {0}",
            [UiTextKey.ManagedMigrationReviewSpaceIdFormat] =
                "Space: {0}",
            [UiTextKey.ManagedMigrationReviewSourceRootFormat] =
                "Source root: {0}",
            [UiTextKey.ManagedMigrationReviewTargetRootFormat] =
                "Target root: {0}",
            [UiTextKey.ManagedMigrationReviewSourceIdentityFormat] =
                "Source identity: volume {0}, file ID {1}, ancestry verified: {2}.",
            [UiTextKey.ManagedMigrationReviewTargetIdentityFormat] =
                "Target identity: volume {0}, file ID {1}, ancestry verified: {2}.",
            [UiTextKey.ManagedMigrationReviewDescriptorFormat] =
                "Descriptor SHA-256: source {0}; target {1}.",
            [UiTextKey.ManagedMigrationReviewRegistryFormat] =
                "Registry generation {0}; SHA-256 {1}.",
            [UiTextKey.ManagedMigrationReviewInventoryFormat] =
                "Inventory SHA-256: {0}.",
            [UiTextKey.ManagedMigrationReviewSourceDatabaseFormat] =
                "Source database: {0} bytes; SHA-256 {1}.",
            [UiTextKey.ManagedMigrationReviewTargetDatabaseFormat] =
                "Target database: {0} bytes; SHA-256 {1}.",
            [UiTextKey.ManagedMigrationReviewMigrationsFormat] =
                "Applied migrations: {0}.",
            [UiTextKey.ManagedMigrationReviewMaintenanceEpochFormat] =
                "Maintenance epoch: {0}.",
            [UiTextKey.ManagedMigrationReviewUnknownNote] =
                "Any unavailable review value is shown as {0}; it is not a "
                + "success value.",
            [UiTextKey.ManagedMigrationNoMigrations] = "none",
            [UiTextKey.LibrarySoftwareLaunchReviewButton] = "Check selected launch entry",
            [UiTextKey.LibrarySoftwareLaunchReviewHelp] =
                "Select one registered launch entry explicitly, then check that exact choice. Checking "
                + "never starts software.",
            [UiTextKey.LibrarySoftwareLaunchReviewNoSelection] =
                "Select one registered launch entry explicitly before checking it.",
            [UiTextKey.LibrarySoftwareLaunchReviewConfirmedFormat] =
                "Checked launch entry: {0}. No software was started.",
            [UiTextKey.LibrarySoftwareLaunchReviewFailed] =
                "The selected launch entry could not be checked. Refresh and select it again.",
            [UiTextKey.LibrarySoftwareImportButton] =
                "Import software package",
            [UiTextKey.LibrarySoftwareImportUnavailable] =
                "Software package import is unavailable in this space. "
                + "Use a ready managed space; no default software path is created.",
            [UiTextKey.LibrarySoftwareImportCommittedFormat] =
                "Software package registered (asset {0}). The source is kept, "
                + "and no launcher was executed.",
            [UiTextKey.LibrarySoftwareImportCleanupPendingFormat] =
                "Software package registered (asset {0}), but managed cleanup "
                + "is still unconfirmed. Do not import it again.",
            [UiTextKey.LibrarySoftwareImportRefreshFailedFormat] =
                "{0} The library refresh failed ({1}).",
            [UiTextKey.LibrarySoftwareImportCancelled] =
                "Software package import was cancelled.",
            [UiTextKey.LibrarySoftwareImportFailedFormat] =
                "Software package import did not complete ({0}).",
            [UiTextKey.LibrarySoftwareLaunchButton] =
                "Launch software",
            [UiTextKey.LibrarySoftwareLaunchUnavailable] =
                "Launching is unavailable for this software selection. "
                + "Use an active managed software entry; no path or launcher "
                + "is inferred.",
            [UiTextKey.LibrarySoftwareLaunchStarted] =
                "The software launch started.",
            [UiTextKey.LibrarySoftwareLaunchExisting] =
                "This launch is already active; its existing owner is retained.",
            [UiTextKey.LibrarySoftwareLaunchCancelled] =
                "The software launch request was cancelled.",
            [UiTextKey.LibrarySoftwareLaunchChanged] =
                "The software selection changed. Reload the choices and "
                + "select an entry again.",
            [UiTextKey.LibrarySoftwareLaunchFailed] =
                "The software launch request did not complete.",
            [UiTextKey.SoftwareLaunchTitle] = "Launch software",
            [UiTextKey.SoftwareLaunchIdentityHeading] =
                "Launch target confirmation",
            [UiTextKey.SoftwareLaunchIdentitySpaceNameLabel] =
                "Current space name",
            [UiTextKey.SoftwareLaunchIdentitySpaceIdLabel] =
                "Full Space ID",
            [UiTextKey.SoftwareLaunchIdentityPackageNameLabel] =
                "Software package display name",
            [UiTextKey.SoftwareLaunchIdentityPackageFilenameLabel] =
                "Registered filename",
            [UiTextKey.SoftwareLaunchIdentitySelectedEntryLabel] =
                "Selected launch entry",
            [UiTextKey.SoftwareLaunchIdentityNoEntrySelected] =
                "No launch entry selected",
            [UiTextKey.SoftwareLaunchDescription] =
                "Choose one explicitly configured launch entry. Loading "
                + "choices does not run software.",
            [UiTextKey.SoftwareLaunchChoiceLabel] = "Launch entry",
            [UiTextKey.SoftwareLaunchChoiceNumberFormat] = "{0}. {1}",
            [UiTextKey.SoftwareLaunchRefresh] = "Refresh choices",
            [UiTextKey.SoftwareLaunchStart] = "Start selected entry",
            [UiTextKey.SoftwareLaunchClose] = "Close",
            [UiTextKey.SoftwareLaunchLoading] =
                "Loading launch choices...",
            [UiTextKey.SoftwareLaunchReady] =
                "Choose one launch entry explicitly.",
            [UiTextKey.SoftwareLaunchNoLaunchConfig] =
                "No launch entry is configured for this software package.",
            [UiTextKey.SoftwareLaunchSelectionReady] =
                "The selected launch entry is ready.",
            [UiTextKey.SoftwareLaunchStarting] =
                "The software launch request is in progress.",
            [UiTextKey.SoftwareLaunchStarted] =
                "The software launch started.",
            [UiTextKey.SoftwareLaunchExisting] =
                "This launch is already active; its existing owner is retained.",
            [UiTextKey.SoftwareLaunchCancelled] =
                "The software launch request was cancelled.",
            [UiTextKey.SoftwareLaunchUnavailable] =
                "Launching is unavailable for this software package.",
            [UiTextKey.SoftwareLaunchChanged] =
                "The software or its lifecycle changed. Refresh and choose "
                + "an entry again.",
            [UiTextKey.SoftwareLaunchInvalidManifest] =
                "The software launch configuration is invalid.",
            [UiTextKey.SoftwareLaunchFailed] =
                "The software launch request did not complete.",
            [UiTextKey.SoftwareLaunchUnknown] =
                "The software launch result is unknown. Do not start it again.",
            [UiTextKey.SoftwareSourceCleanupTitle] =
                "Keep imported source files",
            [UiTextKey.SoftwareSourceCleanupDescription] =
                "The software package was imported successfully. The original "
                + "source folder is still on disk and has not been changed.",
            [UiTextKey.SoftwareSourceCleanupSourceHeading] =
                "Historical source",
            [UiTextKey.SoftwareSourceCleanupSourceFormat] = "{0}: {1}",
            [UiTextKey.SoftwareSourceCleanupSourceDirectory] = "Folder",
            [UiTextKey.SoftwareSourceCleanupSourceStatsFormat] =
                "Files: {0:N0}; directories: {1:N0}; bytes: {2:N0}.",
            [UiTextKey.SoftwareSourceCleanupPublishedHeading] =
                "Managed publication",
            [UiTextKey.SoftwareSourceCleanupPublishedFormat] =
                "Payload: {0}",
            [UiTextKey.SoftwareSourceCleanupPublishedAtFormat] =
                "Verified: {0:g}",
            [UiTextKey.SoftwareSourceCleanupIdentityFormat] =
                "Package: {0}; import operation: {1}; asset: {2}",
            [UiTextKey.SoftwareSourceCleanupDecisionHeading] =
                "Cleanup decision",
            [UiTextKey.SoftwareSourceCleanupDecisionKept] =
                "No cleanup decision is recorded. The source remains in place.",
            [UiTextKey.SoftwareSourceCleanupDecisionDeclined] =
                "The source is kept and the decision is recorded.",
            [UiTextKey.SoftwareSourceCleanupKeepExplanation] =
                "Closing keeps the source for now without recording a decision. "
                + "The imported software is not rolled back or imported again.",
            [UiTextKey.SoftwareSourceCleanupKeep] =
                "Keep source and don't ask again",
            [UiTextKey.SoftwareSourceCleanupClose] = "Keep for now",
            [UiTextKey.SoftwareSourceCleanupWorking] =
                "Recording the cleanup decision...",
            [UiTextKey.SoftwareSourceCleanupDeclined] =
                "The cleanup decision was recorded.",
            [UiTextKey.SoftwareSourceCleanupUnknown] =
                "The cleanup decision result is unknown. The imported software "
                + "remains available; no retry was attempted.",
            [UiTextKey.SoftwareSourceCleanupCancelled] =
                "The cleanup dialog was cancelled. No cleanup decision was recorded.",
            [UiTextKey.SoftwareImportTitle] = "Import software package",
            [UiTextKey.SoftwareImportDescription] =
                "Choose one ZIP or complete folder. Preview files and directories, "
                + "then explicitly configure zero or more launch entries. "
                + "Nothing is executed.",
            [UiTextKey.SoftwareImportTargetSpaceHeading] = "Import destination space",
            [UiTextKey.SoftwareImportTargetSpaceNameLabel] = "Space name",
            [UiTextKey.SoftwareImportTargetSpaceIdLabel] = "Full Space ID",
            [UiTextKey.SoftwareImportTargetSpaceHelp] =
                "This package is bound only to the current Host's space.",
            [UiTextKey.SoftwareImportChooseZip] = "Choose ZIP",
            [UiTextKey.SoftwareImportChooseFolder] = "Choose folder",
            [UiTextKey.SoftwareImportChooseZipPickerTitle] =
                "Choose a software ZIP",
            [UiTextKey.SoftwareImportChooseFolderPickerTitle] =
                "Choose a complete software folder",
            [UiTextKey.SoftwareImportChooseSourcePrompt] =
                "Choose a ZIP or complete folder to inspect its exact contents.",
            [UiTextKey.SoftwareImportPreviewHeading] =
                "Recognized package",
            [UiTextKey.SoftwareImportInventoryHeading] =
                "Complete file tree",
            [UiTextKey.SoftwareImportInventoryHelp] =
                "Directory nodes can be expanded. Every item comes from the "
                + "read-only preview inventory.",
            [UiTextKey.SoftwareImportPreviewSourceFormat] =
                "Source: {0}; {1}",
            [UiTextKey.SoftwareImportPreviewCountsFormat] =
                "Files: {0}; directories: {1}.",
            [UiTextKey.SoftwareImportPreviewBytesFormat] =
                "File bytes: {0:N0}.",
            [UiTextKey.SoftwareImportPreviewInventoryShaFormat] =
                "Inventory SHA-256: {0}",
            [UiTextKey.SoftwareImportDisplayNameLabel] =
                "Library display name",
            [UiTextKey.SoftwareImportDisplayNamePlaceholder] =
                "Enter a display name",
            [UiTextKey.SoftwareImportLaunchEntriesHeading] =
                "Launch entries",
            [UiTextKey.SoftwareImportLaunchEntriesHelp] =
                "No entry is required. Search complete preview relative paths, "
                + "choose a file explicitly, then enter arguments one per line "
                + "and an exact inventory working directory (empty means the "
                + "package root). The current launcher recognizes only ordinary "
                + ".exe files; non-.exe files remain selectable for "
                + "inventory-compatible registration, and no entry is run or "
                + "tested here.",
            [UiTextKey.SoftwareCatalogHeading] =
                "Registered software inventory",
            [UiTextKey.SoftwareCatalogHelp] =
                "Read-only entries from the registered package manifest. "
                + "This does not inspect the current disk contents.",
            [UiTextKey.SoftwareCatalogLoading] =
                "Reading the registered software inventory...",
            [UiTextKey.SoftwareCatalogUnavailable] =
                "Registered software inventory viewing is unavailable "
                + "for this host.",
            [UiTextKey.SoftwareCatalogSourceChanged] =
                "The software package changed while its inventory was "
                + "being read. Select it again.",
            [UiTextKey.SoftwareCatalogInactive] =
                "The package is no longer active. Entries below come from "
                + "the registered manifest.",
            [UiTextKey.SoftwareCatalogLimitReached] =
                "The registered software inventory exceeds the display limit.",
            [UiTextKey.SoftwareCatalogInvalid] =
                "The registered software inventory is invalid.",
            [UiTextKey.SoftwareCatalogFailed] =
                "The registered software inventory could not be read.",
            [UiTextKey.SoftwareCatalogCountsFormat] =
                "Files {0:N0} · Directories {1:N0} · Showing {2:N0}/{3:N0}",
            [UiTextKey.SoftwareCatalogDirectory] = "Directory",
            [UiTextKey.SoftwareCatalogFileFormat] = "File · {0}",
            [UiTextKey.SoftwareCatalogEntryAccessibleNameFormat] =
                "Registered software inventory entry {0}",
            [UiTextKey.SoftwareCatalogLaunchEntriesHeading] =
                "Registered launch entries",
            [UiTextKey.SoftwareCatalogLaunchEntryFormat] =
                "Launch entry {0} · {1}",
            [UiTextKey.SoftwareCatalogPackageRoot] =
                "Working directory: package root",
            [UiTextKey.SoftwareCatalogWorkingDirectoryFormat] =
                "Working directory: {0}",
            [UiTextKey.SoftwareCatalogEmpty] =
                "No registered inventory entries.",
            [UiTextKey.SoftwareCatalogSearchNoMatch] =
                "No registered inventory entry matches this search.",
            [UiTextKey.SoftwareCatalogSearchCountsFormat] =
                "Matches {0:N0} of {1:N0} · Files {2:N0} · "
                + "Directories {3:N0} · Showing {4:N0}/{5:N0}",
            [UiTextKey.SoftwareCatalogLaunchEmpty] =
                "No launch entry is registered for this package.",
            [UiTextKey.SoftwareLaunchHistoryHeading] =
                "Recent registered launch records",
            [UiTextKey.SoftwareLaunchHistoryHelp] =
                "Durable launch attempts for this package, newest first. "
                + "These are historical ledger facts, not a claim that a "
                + "process is currently running. Arguments and paths are "
                + "not shown. Older records can be loaded in bounded pages.",
            [UiTextKey.SoftwareLaunchHistoryEmpty] =
                "No launch record is registered for this package.",
            [UiTextKey.SoftwareLaunchHistoryEmptyFiltered] =
                "No registered launch record matches the current entry "
                + "and state scope. Clear filters to see other records.",
            [UiTextKey.SoftwareLaunchHistoryUnavailable] =
                "Registered software launch records are unavailable for "
                + "this host.",
            [UiTextKey.SoftwareLaunchHistoryFailed] =
                "The registered launch records could not be read.",
            [UiTextKey.SoftwareLaunchHistoryTruncated] =
                "Older launch records remain stored, but this host cannot "
                + "page through them.",
            [UiTextKey.SoftwareLaunchHistoryEntryFilterHelp] =
                "Select one registered launch entry, then view only its "
                + "durable launch records. The whole package remains the "
                + "default scope.",
            [UiTextKey.SoftwareLaunchHistoryFilterSelectedEntry] =
                "View selected entry history",
            [UiTextKey.SoftwareLaunchHistoryShowAllEntries] =
                "Show whole package",
            [UiTextKey.SoftwareLaunchHistoryStatusLabel] =
                "Historical ledger state",
            [UiTextKey.SoftwareLaunchHistoryStatusHelp] =
                "Filter by the persisted ledger state. Unknown is not "
                + "Not started, and Running record does not establish "
                + "current liveness. This history condition never "
                + "inspects processes or launches software.",
            [UiTextKey.SoftwareLaunchHistoryStatusAll] =
                "All states",
            [UiTextKey.SoftwareLaunchHistoryApplyStatus] =
                "View history for selected state",
            [UiTextKey.SoftwareLaunchHistoryShowAllStatuses] =
                "Show all states",
            [UiTextKey.SoftwareLaunchHistoryEntryAndStatusFilterFormat] =
                "Showing launch entry {0} with historical ledger state "
                + "“{1}” only.",
            [UiTextKey.SoftwareLaunchHistoryWholePackageStatusFilterFormat] =
                "Showing the whole package with historical ledger state "
                + "“{0}” only.",
            [UiTextKey.SoftwareLaunchHistoryEntryFilterFormat] =
                "Showing launch entry {0} only.",
            [UiTextKey.SoftwareLaunchHistoryAllEntriesFormat] =
                "Showing launch records for the whole package.",
            [UiTextKey.SoftwareLaunchHistoryRefresh] =
                "Refresh launch records",
            [UiTextKey.SoftwareLaunchHistoryLoadMore] =
                "Load older launch records",
            [UiTextKey.SoftwareLaunchHistoryLoading] =
                "Loading registered launch records...",
            [UiTextKey.SoftwareLaunchHistoryEntryFormat] =
                "Launch entry {0} · {1}",
            [UiTextKey.SoftwareLaunchHistoryUpdatedFormat] =
                "Last recorded state time: {0}",
            [UiTextKey.SoftwareLaunchHistoryIdFormat] =
                "Launch record ID: {0}",
            [UiTextKey.SoftwareLaunchHistoryAccessibleFormat] =
                "Persisted launch history. {0}. {1}. {2}",
            [UiTextKey.SoftwareLaunchHistoryStateStarting] =
                "Starting record",
            [UiTextKey.SoftwareLaunchHistoryStateCreatedSuspended] =
                "Created suspended",
            [UiTextKey.SoftwareLaunchHistoryStateRunning] =
                "Running record",
            [UiTextKey.SoftwareLaunchHistoryStateUnknown] = "Unknown",
            [UiTextKey.SoftwareLaunchHistoryStateExited] = "Exited",
            [UiTextKey.SoftwareLaunchHistoryStateNotStarted] =
                "Not started",
            [UiTextKey.SoftwareImportRecordHeading] =
                "Original import record",
            [UiTextKey.SoftwareImportRecordHelp] =
                "Read-only facts for this exact registered package. "
                + "This does not launch software, retry an import, or "
                + "clean up the source.",
            [UiTextKey.SoftwareImportRecordAction] =
                "View import record",
            [UiTextKey.SoftwareImportRecordLoading] =
                "Reading the original software import record...",
            [UiTextKey.SoftwareImportRecordUnavailable] =
                "The original software import record is unavailable for "
                + "this host.",
            [UiTextKey.SoftwareImportRecordNotFound] =
                "No import record exists for this exact operation.",
            [UiTextKey.SoftwareImportRecordIdentityMismatch] =
                "The import record does not match this registered package. "
                + "No record details are shown.",
            [UiTextKey.SoftwareImportRecordFailed] =
                "The original software import record could not be read.",
            [UiTextKey.SoftwareImportRecordCancelled] =
                "Reading the import record was cancelled. You can try again.",
            [UiTextKey.SoftwareImportRecordOperationFormat] =
                "Import operation ID: {0}",
            [UiTextKey.SoftwareImportRecordSourceFormat] =
                "Source type: {0}",
            [UiTextKey.SoftwareImportRecordSourceDirectory] =
                "Directory",
            [UiTextKey.SoftwareImportRecordSourceZip] =
                "ZIP archive",
            [UiTextKey.SoftwareImportRecordSourceUnknown] =
                "Unknown",
            [UiTextKey.SoftwareImportRecordAccessibleFormat] =
                "Original import record. {0}. {1}. {2}. {3}. {4}. {5}",
            [UiTextKey.SoftwareCatalogLoadMore] =
                "Load more inventory entries",
            [UiTextKey.SoftwareImportAddLaunchEntry] =
                "Add launch entry",
            [UiTextKey.SoftwareImportRemoveLaunchEntry] = "Remove",
            [UiTextKey.SoftwareImportLaunchFileLabel] =
                "Launch file",
            [UiTextKey.SoftwareImportLaunchCandidateSearchLabel] =
                "Find launch file candidates",
            [UiTextKey.SoftwareImportLaunchCandidateSearchPlaceholder] =
                "Search complete relative paths",
            [UiTextKey.SoftwareImportClearLaunchCandidateSearch] =
                "Clear search",
            [UiTextKey.SoftwareImportShowAllLaunchCandidates] =
                "Show all files (non-.exe files cannot be launched)",
            [UiTextKey.SoftwareImportLaunchCandidateListLabel] =
                "Matching preview files",
            [UiTextKey.SoftwareImportLaunchCandidateSelect] =
                "Use selected file",
            [UiTextKey.SoftwareImportLaunchNoSelectedFile] =
                "No launch file is selected.",
            [UiTextKey.SoftwareImportLaunchSelectedFileFormat] =
                "Selected file: {0}",
            [UiTextKey.SoftwareImportLaunchSelectedFileExecutableHint] =
                "The current launch planner recognizes this .exe extension. "
                + "This dialog does not verify that the file can run.",
            [UiTextKey.SoftwareImportLaunchSelectedFileNonExecutableHint] =
                "The current software launcher cannot start this non-.exe "
                + "file. It can still be registered for inventory "
                + "compatibility, but this dialog does not verify that any "
                + "program can run.",
            [UiTextKey.SoftwareImportLaunchSelectedFileMissingHint] =
                "This path is not present in the current preview file inventory.",
            [UiTextKey.SoftwareImportLaunchCandidateCountFormat] =
                "{0} shown of {1} files in the current scope",
            [UiTextKey.SoftwareImportLaunchCandidateEmptyNoFiles] =
                "This preview contains no files.",
            [UiTextKey.SoftwareImportLaunchCandidateEmptyNoExecutables] =
                "No .exe files are available in this preview. Turn on "
                + "“Show all files” to inspect non-.exe entries; those entries "
                + "cannot be launched.",
            [UiTextKey.SoftwareImportLaunchCandidateEmptyNoMatches] =
                "No preview file has a complete relative path containing this "
                + "search text.",
            [UiTextKey.SoftwareImportArgumentsLabel] =
                "Arguments, one per line",
            [UiTextKey.SoftwareImportArgumentsPlaceholder] =
                "Each line is one argument",
            [UiTextKey.SoftwareImportWorkingDirectoryLabel] =
                "Relative working directory",
            [UiTextKey.SoftwareImportWorkingDirectoryPlaceholder] =
                "Empty means the package root",
            [UiTextKey.SoftwareImportNoLaunchEntries] =
                "No launch entry is configured.",
            [UiTextKey.SoftwareImportSubmit] = "Import package",
            [UiTextKey.SoftwareImportQuery] = "Query import status",
            [UiTextKey.SoftwareImportClose] = "Close",
            [UiTextKey.SoftwareImportBusy] =
                "The software import operation is in progress.",
            [UiTextKey.SoftwareImportCancelling] =
                "Cancelling and waiting for the current import work to finish...",
            [UiTextKey.SoftwareImportCancelled] =
                "The software import operation was cancelled.",
            [UiTextKey.SoftwareImportKeepDraft] =
                "Keep current draft",
            [UiTextKey.SoftwareImportReplaceDraft] =
                "Switch to new source",
            [UiTextKey.SoftwareImportDraftRetained] =
                "The original source and draft are unchanged. Check the source below before importing.",
            [UiTextKey.SoftwareImportConfirmRetained] =
                "The source did not change. The draft below is for the original source. Choose another source or keep the current draft.",
            [UiTextKey.SoftwareImportReviewReplacementFormat] =
                "New source checked. {0}. {1} {2} Switching replaces the draft name and clears its launch entries. You still need to import the package.",
            [UiTextKey.SoftwareImportPreviewLoading] =
                "Inspecting the selected source...",
            [UiTextKey.SoftwareImportPreviewReady] =
                "The source preview is ready.",
            [UiTextKey.SoftwareImportShuttingDown] =
                "TraceFold is shutting down; no new import was started.",
            [UiTextKey.SoftwareImportInvalid] = "The request is invalid.",
            [UiTextKey.SoftwareImportUnsupported] =
                "The selected package or path is unsupported.",
            [UiTextKey.SoftwareImportUnknown] =
                "The import result is unknown. The same Import ID must be queried; "
                + "do not reimport.",
            [UiTextKey.SoftwareImportFailed] =
                "The software import failed.",
            [UiTextKey.SoftwareImportRecoveryRequired] =
                "The operation requires recovery and cannot be reimported.",
            [UiTextKey.SoftwareImportPreviewFailedFormat] =
                "The source preview failed: {0}.",
            [UiTextKey.SoftwareImportImportFailedFormat] =
                "{0} ({1})",
            [UiTextKey.SoftwareImportFailureDetailFormat] =
                "code {0}; phase {1}",
            [UiTextKey.SoftwareImportCommittedFormat] =
                "Registered software package asset {0}. The source is retained; "
                + "launcher availability and execution were not verified.",
            [UiTextKey.SoftwareImportCommittedCleanupFormat] =
                "Registered software package asset {0}, but managed cleanup is "
                + "unconfirmed. The original owner remains retained; do not reimport.",
            [UiTextKey.SoftwareImportOperationFormat] =
                "Import operation: {0}",
            [UiTextKey.SoftwareImportValidationDisplayName] =
                "Enter a display name of at most 256 characters.",
            [UiTextKey.SoftwareImportValidationLaunchFile] =
                "Choose an exact file from the preview inventory.",
            [UiTextKey.SoftwareImportValidationWorkingDirectory] =
                "Use an exact preview directory or leave the working directory empty.",
            [UiTextKey.SoftwareImportValidationArguments] =
                "Use at most 32 arguments, each at most 2,048 characters, "
                + "with at most 8,192 total characters.",
            [UiTextKey.SoftwareImportValidationTooMany] =
                "At most 32 launch entries are allowed.",
            [UiTextKey.SoftwareImportDefaultDisplayName] =
                "Software package",
            [UiTextKey.SoftwareImportSourceKindZip] = "ZIP archive",
            [UiTextKey.SoftwareImportSourceKindDirectory] = "folder",
            [UiTextKey.SoftwareImportSourceKindUnknown] = "unknown source",
            ["DiagnosticsUnknownItemTitleFormat"] = "Diagnostic item: {0}",
            ["DiagnosticsGenericHealthyConclusion"] =
                "Diagnostic check completed successfully.",
            ["DiagnosticsGenericIssueConclusion"] =
                "The diagnostic check reported a problem.",
            ["DiagnosticsGenericIssueImpact"] =
                "The related TraceFold feature may be unavailable.",
            ["DiagnosticsGenericIssueGuidance"] =
                "Check the stable error code and local logs, then run diagnostics again.",
            ["DiagnosticsUnknownFactLabelFormat"] = "Diagnostic detail ({0})",
            ["DiagnosticsUnknownActionLabelFormat"] = "Diagnostic action ({0})"
        };

    public static string Get(string key) =>
        Values.TryGetValue(key, out string? value)
            ? value
            : throw new KeyNotFoundException(
                $"Missing fallback UI string: {key}");
}
