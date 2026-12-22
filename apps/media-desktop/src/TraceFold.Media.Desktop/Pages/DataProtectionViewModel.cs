using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;

namespace TraceFold.Media.Desktop.Pages;

public sealed record BackupIntentOption(
    string Label,
    UserDataBackupIntent Value);

public sealed record RestoreCreationModeOption(
    string Label,
    UserDataRestoreNewSpaceCreationMode Value);

public enum DataProtectionInspectionOriginalsScope
{
    All,
    Omitted
}

public sealed record DataProtectionInspectionOriginalsScopeOption(
    string Label,
    DataProtectionInspectionOriginalsScope Value);

public sealed class DataProtectionRestoreFailureSnapshot
{
    public DataProtectionRestoreFailureSnapshot(
        UserDataProtectionRestoreFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        string[] knownOwnedPaths = [.. failure.KnownOwnedPaths];
        KnownOwnedPaths = Array.AsReadOnly(knownOwnedPaths);
        Failure = failure with
        {
            KnownOwnedPaths = KnownOwnedPaths,
            Review = null
        };
    }

    public UserDataProtectionRestoreFailure Failure { get; }

    public IReadOnlyList<string> KnownOwnedPaths { get; }
}

internal sealed record RestoreOpenTarget(
    SpaceId SpaceId,
    Guid BackupId,
    DesktopSpaceIdentity HostIdentity,
    long Generation);

internal sealed record CreatedBackupFolderOpenTarget(
    UserDataBackupCreationResult CreatedResult,
    DesktopSpaceIdentity HostIdentity,
    long Generation);

public sealed partial class BackupOriginalCandidateViewModel
    : ObservableObject
{
    private readonly Action<BackupOriginalCandidateViewModel, bool>
        _selectionChanged;
    private bool _isSelected;

    public BackupOriginalCandidateViewModel(
        UserDataBackupOriginalCandidate candidate,
        bool isSelected,
        Action<BackupOriginalCandidateViewModel, bool> selectionChanged)
    {
        Candidate = candidate
            ?? throw new ArgumentNullException(nameof(candidate));
        _selectionChanged = selectionChanged
            ?? throw new ArgumentNullException(nameof(selectionChanged));
        _isSelected = isSelected;
    }

    public UserDataBackupOriginalCandidate Candidate { get; }

    public Guid AssetId => Candidate.AssetId;

    public string DisplayName => Candidate.DisplayName;

    public string ActualFilename => Candidate.ActualFilename;

    public string ByteLengthText => string.Format(
        CultureInfo.CurrentCulture,
        "{0:N0} B",
        Candidate.ByteLength);

    public string Summary => string.IsNullOrWhiteSpace(DisplayName)
        || string.Equals(
            DisplayName,
            ActualFilename,
            StringComparison.Ordinal)
            ? ActualFilename
            : $"{DisplayName} — {ActualFilename}";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                _selectionChanged(this, value);
            }
        }
    }

    internal void SynchronizeSelection(bool selected)
    {
        if (_isSelected == selected)
            return;

        _isSelected = selected;
        OnPropertyChanged(nameof(IsSelected));
    }
}

public sealed class SelectedBackupOriginalViewModel
{
    public SelectedBackupOriginalViewModel(
        UserDataBackupOriginalCandidate candidate,
        string removeLabel,
        string removeAccessibleName,
        Action<Guid> remove)
    {
        Candidate = candidate
            ?? throw new ArgumentNullException(nameof(candidate));
        ArgumentNullException.ThrowIfNull(remove);
        RemoveLabel = removeLabel;
        RemoveAccessibleName = removeAccessibleName;
        RemoveCommand = new RelayCommand(
            () => remove(Candidate.AssetId));
    }

    public UserDataBackupOriginalCandidate Candidate { get; }

    public Guid AssetId => Candidate.AssetId;

    public string Summary => string.IsNullOrWhiteSpace(Candidate.DisplayName)
        || string.Equals(
            Candidate.DisplayName,
            Candidate.ActualFilename,
            StringComparison.Ordinal)
            ? Candidate.ActualFilename
            : $"{Candidate.DisplayName} — {Candidate.ActualFilename}";

    public string ByteLengthText => string.Format(
        CultureInfo.CurrentCulture,
        "{0:N0} B",
        Candidate.ByteLength);

    public string RemoveLabel { get; }

    public string RemoveAccessibleName { get; }

    public IRelayCommand RemoveCommand { get; }
}

public sealed record DataProtectionInspectionCheckViewModel(
    string Name,
    bool Passed,
    string StatusText,
    string AccessibleName);

public sealed record DataProtectionInspectionOriginalViewModel(
    string StatusText,
    string RootKeyText,
    string RelativePathText,
    string DetailsText,
    string AccessibleName);

public sealed partial class DataProtectionViewModel : ObservableObject
{
    private const int InspectionOriginalsPageSize = 20;
    private readonly IDataProtectionBackend _backend;
    private readonly IDataSpacesBackend _managedSpaces;
    private readonly IUiWriteGate _uiWrites;
    private readonly IMetadataEditorRegistry _metadataEditors;
    private readonly IFolderPicker _folderPicker;
    private readonly IFilePathPicker _filePathPicker;
    private readonly IUiStringProvider _strings;
    private readonly ICreatedBackupFolderOpener _createdBackupFolderOpener;
    private readonly DesktopSpaceIdentity _hostIdentity;
    private readonly DesktopSpaceIdentityPresentation _spaceIdentity;
    private readonly string _removeSelectedOriginalLabel;
    private readonly string _removeSelectedOriginalAccessibleNameFormat;
    private readonly string _inspectionIncludedStatus;
    private readonly string _inspectionOmittedStatus;
    private readonly string _inspectionRootFormat;
    private readonly string _inspectionRelativePathFormat;
    private readonly string _inspectionIncludedDetailsFormat;
    private readonly string _inspectionOmittedDetailsFormat;
    private readonly string _inspectionUnknownVersion;
    private readonly string _inspectionOriginalAccessibleNameFormat;
    private readonly string _inspectionOriginalsPageFormat;
    private readonly string _inspectionOriginalsOmittedPageFormat;
    private readonly string _inspectionOriginalsEmptyMessage;
    private readonly string _inspectionOriginalsOmittedEmptyMessage;
    private readonly string _inspectionOriginalsScopeAllFormat;
    private readonly string _inspectionOriginalsScopeOmittedFormat;
    private readonly string _inspectCreatedBackupAccessibleNameFormat;
    private readonly string _openCreatedBackupFolderAccessibleNameFormat;
    private readonly string _backupRequestScopeFormat;
    private readonly string _backupRequestOriginalCountFormat;
    private readonly RelayCommand _inspectionPreviousOriginalsCommand;
    private readonly RelayCommand _inspectionNextOriginalsCommand;
    private readonly object _backupCreationSync = new();
    private readonly object _inspectionSync = new();
    private readonly object _createdBackupFolderOpenSync = new();
    private readonly object _restoreCancellationSync = new();
    private readonly Dictionary<
        UserDataProtectionRestoreReview,
        Task<bool>> _restoreCancellationTasks =
        new(RestoreReviewReferenceComparer.Instance);
    private readonly Dictionary<Guid, UserDataBackupOriginalCandidate>
        _selectedBackupOriginals = [];
    private readonly Dictionary<Guid, SelectedBackupOriginalViewModel>
        _selectedBackupOriginalRows = [];
    private CancellationTokenSource? _backupCandidateCancellation;
    private CancellationTokenSource? _backupCreationCancellation;
    private long _backupCandidateGeneration;
    private string? _backupCandidatesQuery;
    private bool _backupCandidatesQueryCurrent;
    private int? _backupCandidatesNextOffset;
    private Task? _backupCandidateLoadTask;
    private bool _synchronizingBackupSelection;
    private int _restoreInputRevision;
    private Task _restoreRequest = Task.CompletedTask;
    private long _inspectionRevision;
    private bool _isBusy;
    private bool _isInspecting;
    private int _inspectionViewActive;
    private int _backupDestinationRevision;
    private CancellationTokenSource? _pathPicker;
    private Task _pathPickerCompletion = Task.CompletedTask;
    private string? _backupPickerFailure;
    private string? _restorePickerFailure;
    private bool _restoreConfirmed;
    private string _backupDestinationParentDirectory = string.Empty;
    private string _backupDirectoryName = string.Empty;
    private string _backupSearchText = string.Empty;
    private string _backupStatusMessage = string.Empty;
    private string _backupCandidatesPageText = string.Empty;
    private string _backupManifestPath = string.Empty;
    private string _inspectionStatusMessage = string.Empty;
    private string _inspectionIdentityText = string.Empty;
    private string _inspectionCompletenessText = string.Empty;
    private string _inspectionOriginalsText = string.Empty;
    private string _inspectionOriginalsEmptyText = string.Empty;
    private string _inspectionOriginalsPageText = string.Empty;
    private string _inspectionOriginalsScopeCountText = string.Empty;
    private string _inspectionUiPreferencesCoverageText = string.Empty;
    private string _inspectionChecksSummaryText = string.Empty;
    private string _restoreTargetParentDirectory = string.Empty;
    private string _restoreTargetDirectoryName = string.Empty;
    private string _restoreNewSpaceDisplayName = string.Empty;
    private string _restoreStatusMessage = string.Empty;
    private string _restoreReviewSummary = string.Empty;
    private string _restoreReviewTarget = string.Empty;
    private string _restoreWarningsText = string.Empty;
    private BackupIntentOption? _selectedBackupIntent;
    private RestoreCreationModeOption? _selectedCreationMode;
    private UserDataProtectionRestoreReview? _restoreReview;
    private UserDataBackupCreationResult? _createdBackupResult;
    private RestoreOpenTarget? _restoreOpenTarget;
    private long _restoreOpenTargetGeneration;
    private bool _isOpeningRestoredSpace;
    private string _restoreOpenStatusMessage = string.Empty;
    private CancellationTokenSource? _inspectionCancellation;
    private TaskCompletionSource? _inspectionCompletion;
    private CancellationTokenSource? _createdBackupFolderOpenCancellation;
    private TaskCompletionSource? _createdBackupFolderOpenCompletion;
    private CreatedBackupFolderOpenTarget? _createdBackupFolderOpenTarget;
    private long _createdBackupFolderOpenTargetGeneration;
    private long _createdBackupFolderOpenOperationGeneration;
    private bool _isOpeningCreatedBackupFolder;
    private string _createdBackupFolderOpenStatusMessage = string.Empty;
    private DataProtectionRestoreFailureSnapshot? _latestRestoreFailure;
    private Visibility _backupOriginalsVisibility = Visibility.Collapsed;
    private Visibility _backupCandidatesEmptyVisibility = Visibility.Collapsed;
    private Visibility _loadMoreBackupCandidatesVisibility = Visibility.Collapsed;
    private Visibility _restoreReviewVisibility = Visibility.Collapsed;
    private Visibility _inspectionResultVisibility = Visibility.Collapsed;
    private Visibility _inspectionPreviousOriginalsVisibility =
        Visibility.Collapsed;
    private Visibility _inspectionNextOriginalsVisibility =
        Visibility.Collapsed;
    private Visibility _inspectionOriginalsEmptyVisibility =
        Visibility.Collapsed;
    private Visibility _restoreWarningsVisibility = Visibility.Collapsed;
    private Visibility _restoreAppliedVisibility = Visibility.Collapsed;
    private Visibility _restoreOpenVisibility = Visibility.Collapsed;
    private Visibility _restoreOpenStatusVisibility = Visibility.Collapsed;
    private string _restoreAppliedText = string.Empty;
    private UserDataBackupOriginalMember[] _inspectionOriginalMembers = [];
    private UserDataBackupOriginalIssue[] _inspectionOriginalIssues = [];
    private int _inspectionOriginalsPage;
    private UserDataBackupOriginalMember[] _reviewMembers = [];
    private UserDataBackupOriginalIssue[] _reviewIssues = [];
    private int _reviewOriginalsPage;
    private bool _reviewOmittedOnly;
    private string _reviewOriginalsSummary = string.Empty;
    private string _reviewOriginalsPageText = string.Empty;
    private IReadOnlyList<DataProtectionInspectionOriginalViewModel>
        _reviewOriginals = [];
    private DataProtectionInspectionOriginalsScopeOption?
        _selectedInspectionOriginalsScope;

    public DataProtectionViewModel(
        IDataProtectionBackend backend,
        IDataSpacesBackend managedSpaces,
        IUiWriteGate uiWrites,
        IMetadataEditorRegistry metadataEditors,
        IFolderPicker folderPicker,
        IFilePathPicker filePathPicker,
        ICreatedBackupFolderOpener createdBackupFolderOpener,
        DesktopSpaceIdentity hostIdentity,
        DesktopSpaceIdentityPresentation spaceIdentity,
        IUiStringProvider strings)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _managedSpaces = managedSpaces
            ?? throw new ArgumentNullException(nameof(managedSpaces));
        _uiWrites = uiWrites ?? throw new ArgumentNullException(nameof(uiWrites));
        _metadataEditors = metadataEditors
            ?? throw new ArgumentNullException(nameof(metadataEditors));
        _folderPicker = folderPicker
            ?? throw new ArgumentNullException(nameof(folderPicker));
        _filePathPicker = filePathPicker
            ?? throw new ArgumentNullException(nameof(filePathPicker));
        _createdBackupFolderOpener = createdBackupFolderOpener
            ?? throw new ArgumentNullException(
                nameof(createdBackupFolderOpener));
        _hostIdentity = hostIdentity
            ?? throw new ArgumentNullException(nameof(hostIdentity));
        _spaceIdentity = spaceIdentity
            ?? throw new ArgumentNullException(nameof(spaceIdentity));
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));

        Heading = strings.Get(UiTextKey.DataProtectionHeading);
        Description = strings.Get(UiTextKey.DataProtectionDescription);
        BackupHeading = strings.Get(UiTextKey.DataProtectionBackupHeading);
        BackupDescription =
            strings.Get(UiTextKey.DataProtectionBackupDescription);
        BackupIntentLabel =
            strings.Get(UiTextKey.DataProtectionBackupIntentLabel);
        BackupRequestHeading =
            strings.Get(UiTextKey.DataProtectionBackupRequestHeading);
        BackupRequestDescription =
            strings.Get(UiTextKey.DataProtectionBackupRequestDescription);
        BackupRequestSpaceNameLabel =
            strings.Get(UiTextKey.DataSpacesCurrentNameLabel);
        BackupRequestSpaceIdLabel =
            strings.Get(UiTextKey.DataSpacesCurrentIdLabel);
        _backupRequestScopeFormat =
            strings.Get(UiTextKey.DataProtectionBackupRequestScopeFormat);
        _backupRequestOriginalCountFormat =
            strings.Get(
                UiTextKey.DataProtectionBackupRequestOriginalCountFormat);
        BackupDestinationParentLabel =
            strings.Get(UiTextKey.DataProtectionBackupDestinationParentLabel);
        BackupDirectoryNameLabel =
            strings.Get(UiTextKey.DataProtectionBackupDirectoryNameLabel);
        ChooseFolderLabel = strings.Get(UiTextKey.DataProtectionChooseFolder);
        BackupSearchPlaceholder =
            strings.Get(UiTextKey.DataProtectionBackupSearchPlaceholder);
        RefreshBackupCandidatesLabel =
            strings.Get(UiTextKey.DataProtectionRefreshBackupCandidates);
        LoadMoreBackupCandidatesLabel =
            strings.Get(UiTextKey.DataProtectionLoadMoreBackupCandidates);
        NoOriginalCandidatesLabel =
            strings.Get(UiTextKey.DataProtectionNoOriginalCandidates);
        SelectedOriginalsHeading =
            strings.Get(UiTextKey.DataProtectionSelectedOriginalsHeading);
        NoSelectedOriginalsLabel =
            strings.Get(UiTextKey.DataProtectionNoSelectedOriginals);
        _removeSelectedOriginalLabel =
            strings.Get(UiTextKey.DataProtectionRemoveSelectedOriginal);
        _removeSelectedOriginalAccessibleNameFormat =
            strings.Get(
                UiTextKey
                    .DataProtectionRemoveSelectedOriginalAccessibleNameFormat);
        ClearSelectedOriginalsLabel =
            strings.Get(UiTextKey.DataProtectionClearSelectedOriginals);
        CreateBackupLabel = strings.Get(UiTextKey.DataProtectionCreateBackup);
        CancelBackupLabel = strings.Get(UiTextKey.DataProtectionCancelBackup);
        RestoreHeading = strings.Get(UiTextKey.DataProtectionRestoreHeading);
        RestoreDescription =
            strings.Get(UiTextKey.DataProtectionRestoreDescription);
        BackupManifestLabel =
            strings.Get(UiTextKey.DataProtectionBackupManifestLabel);
        ChooseManifestLabel =
            strings.Get(UiTextKey.DataProtectionChooseBackupManifest);
        InspectBackupHeading =
            strings.Get(UiTextKey.DataProtectionInspectHeading);
        InspectBackupDescription =
            strings.Get(UiTextKey.DataProtectionInspectDescription);
        InspectBackupLabel =
            strings.Get(UiTextKey.DataProtectionInspectBackup);
        InspectionOriginalsScopeLabel =
            strings.Get(UiTextKey.DataProtectionInspectOriginalsScopeLabel);
        InspectionOriginalsScopeOptions =
        [
            new(
                strings.Get(
                    UiTextKey.DataProtectionInspectOriginalsScopeAll),
                DataProtectionInspectionOriginalsScope.All),
            new(
                strings.Get(
                    UiTextKey.DataProtectionInspectOriginalsScopeOmitted),
                DataProtectionInspectionOriginalsScope.Omitted)
        ];
        _selectedInspectionOriginalsScope =
            InspectionOriginalsScopeOptions[0];
        InspectionOriginalsHeading =
            strings.Get(UiTextKey.DataProtectionInspectOriginalsHeading);
        InspectionChecksHeading =
            strings.Get(UiTextKey.DataProtectionInspectChecksHeading);
        InspectionCaveatText =
            strings.Get(
                UiTextKey.DataProtectionInspectNotFullRecoverability);
        InspectionOriginalsPreviousLabel =
            strings.Get(UiTextKey.DataProtectionInspectOriginalsPrevious);
        InspectionOriginalsNextLabel =
            strings.Get(UiTextKey.DataProtectionInspectOriginalsNext);
        _inspectionIncludedStatus =
            strings.Get(UiTextKey.DataProtectionInspectOriginalIncluded);
        _inspectionOmittedStatus =
            strings.Get(UiTextKey.DataProtectionInspectOriginalOmitted);
        _inspectionRootFormat =
            strings.Get(UiTextKey.DataProtectionInspectOriginalRootFormat);
        _inspectionRelativePathFormat =
            strings.Get(UiTextKey.DataProtectionInspectOriginalPathFormat);
        _inspectionIncludedDetailsFormat =
            strings.Get(
                UiTextKey.DataProtectionInspectOriginalIncludedDetailsFormat);
        _inspectionOmittedDetailsFormat =
            strings.Get(
                UiTextKey.DataProtectionInspectOriginalOmittedDetailsFormat);
        _inspectionUnknownVersion =
            strings.Get(
                UiTextKey.DataProtectionInspectOriginalVersionUnknown);
        _inspectionOriginalAccessibleNameFormat =
            strings.Get(
                UiTextKey.DataProtectionInspectOriginalAccessibleNameFormat);
        _inspectionOriginalsPageFormat =
            strings.Get(UiTextKey.DataProtectionInspectOriginalsPageFormat);
        _inspectionOriginalsOmittedPageFormat =
            strings.Get(
                UiTextKey.DataProtectionInspectOriginalsOmittedPageFormat);
        _inspectionOriginalsEmptyMessage =
            strings.Get(UiTextKey.DataProtectionInspectOriginalsEmpty);
        _inspectionOriginalsOmittedEmptyMessage =
            strings.Get(
                UiTextKey.DataProtectionInspectOriginalsOmittedEmpty);
        _inspectionOriginalsScopeAllFormat =
            strings.Get(
                UiTextKey.DataProtectionInspectOriginalsScopeAllFormat);
        _inspectionOriginalsScopeOmittedFormat =
            strings.Get(
                UiTextKey.DataProtectionInspectOriginalsScopeOmittedFormat);
        _inspectionPreviousOriginalsCommand = new RelayCommand(
            ShowPreviousInspectionOriginalsPage,
            () => CanShowPreviousInspectionOriginalsPage);
        _inspectionNextOriginalsCommand = new RelayCommand(
            ShowNextInspectionOriginalsPage,
            () => CanShowNextInspectionOriginalsPage);
        ReviewPreviousOriginalsCommand = new RelayCommand(
            () => MoveReviewOriginals(-1),
            () => CanMoveReviewOriginals(-1));
        ReviewNextOriginalsCommand = new RelayCommand(
            () => MoveReviewOriginals(1),
            () => CanMoveReviewOriginals(1));
        InspectBackupCommand = new AsyncRelayCommand(
            InspectBackupAsync,
            () => CanInspectBackup);
        InspectCreatedBackupLabel =
            strings.Get(UiTextKey.DataProtectionInspectCreatedBackup);
        _inspectCreatedBackupAccessibleNameFormat =
            strings.Get(
                UiTextKey
                    .DataProtectionInspectCreatedBackupAccessibleNameFormat);
        OpenCreatedBackupFolderLabel =
            strings.Get(UiTextKey.DataProtectionOpenCreatedBackupFolder);
        _openCreatedBackupFolderAccessibleNameFormat =
            strings.Get(
                UiTextKey
                    .DataProtectionOpenCreatedBackupFolderAccessibleNameFormat);
        InspectCreatedBackupCommand = new AsyncRelayCommand(
            InspectCreatedBackupAsync,
            () => CanInspectCreatedBackup);
        OpenCreatedBackupFolderCommand = new AsyncRelayCommand(
            OpenCreatedBackupFolderAsync,
            () => CanOpenCreatedBackupFolder);
        RestoreTargetParentLabel =
            strings.Get(UiTextKey.DataProtectionRestoreTargetParentLabel);
        RestoreTargetDirectoryNameLabel =
            strings.Get(UiTextKey.DataProtectionRestoreTargetDirectoryNameLabel);
        RestoreNewSpaceNameLabel =
            strings.Get(UiTextKey.DataProtectionRestoreNewSpaceNameLabel);
        RestoreCreationModeLabel =
            strings.Get(UiTextKey.DataProtectionRestoreCreationModeLabel);
        PrepareRestoreLabel =
            strings.Get(UiTextKey.DataProtectionPrepareRestore);
        ReviewHeading = strings.Get(UiTextKey.DataProtectionReviewHeading);
        RestoreConfirmationLabel =
            strings.Get(UiTextKey.DataProtectionRestoreConfirmationLabel);
        CancelRestoreReviewLabel =
            strings.Get(UiTextKey.DataProtectionCancelRestoreReview);
        ApplyRestoreLabel =
            strings.Get(UiTextKey.DataProtectionApplyRestore);
        OpenRestoredSpaceLabel =
            strings.Get(UiTextKey.DataProtectionOpenRestoredSpace);
        OpenRestoredSpaceAccessibleName =
            strings.Get(
                UiTextKey.DataProtectionOpenRestoredSpaceAccessibleName);

        BackupIntentOptions =
        [
            new(
                strings.Get(UiTextKey.DataProtectionBackupMetadataOnly),
                UserDataBackupIntent.MetadataOnly),
            new(
                strings.Get(UiTextKey.DataProtectionBackupSelectedOriginals),
                UserDataBackupIntent.SelectedOriginals)
        ];
        SelectedBackupIntent = BackupIntentOptions[0];
        RestoreCreationModeOptions =
        [
            new(
                strings.Get(UiTextKey.DataProtectionRestoreModeExisting),
                UserDataRestoreNewSpaceCreationMode.CreateInExistingNamespace),
            new(
                strings.Get(UiTextKey.DataProtectionRestoreModeBootstrap),
                UserDataRestoreNewSpaceCreationMode.BootstrapNamespaceAndCreate)
        ];
        SelectedCreationMode = RestoreCreationModeOptions[0];

        ChooseBackupDestinationCommand =
            new AsyncRelayCommand(() => ChoosePathAsync(PathInput.BackupDestination), CanChoosePath);
        RefreshBackupCandidatesCommand =
            new AsyncRelayCommand(RefreshBackupCandidatesAsync);
        LoadMoreBackupCandidatesCommand =
            new AsyncRelayCommand(LoadMoreBackupCandidatesAsync);
        ClearSelectedOriginalsCommand = new RelayCommand(
            ClearSelectedOriginals,
            () => CanClearSelectedOriginals);
        CreateBackupCommand = new AsyncRelayCommand(CreateBackupAsync);
        CancelBackupCommand = new RelayCommand(
            RequestBackupCancellation,
            () => CanCancelBackup);
        ChooseBackupManifestCommand =
            new AsyncRelayCommand(() => ChoosePathAsync(PathInput.Manifest), CanChoosePath);
        ChooseRestoreTargetParentCommand =
            new AsyncRelayCommand(() => ChoosePathAsync(PathInput.RestoreParent), CanChoosePath);
        PrepareRestoreCommand = new AsyncRelayCommand(PrepareRestoreAsync);
        CancelRestoreReviewCommand = new AsyncRelayCommand(
            CancelRestoreReviewAsync,
            () => CanCancelRestoreReview);
        ApplyRestoreCommand = new AsyncRelayCommand(ApplyRestoreAsync);
        OpenRestoredSpaceCommand = new AsyncRelayCommand(
            OpenRestoredSpaceAsync,
            () => CanOpenRestoredSpace);
    }

    public string Heading { get; }
    public string Description { get; }
    public string BackupHeading { get; }
    public string BackupDescription { get; }
    public string BackupIntentLabel { get; }
    public string BackupRequestHeading { get; }
    public string BackupRequestDescription { get; }
    public string BackupRequestSpaceNameLabel { get; }
    public string BackupRequestSpaceIdLabel { get; }
    public string HostIdentityDisplayName => _spaceIdentity.DisplayName;
    public string HostIdentityFullSpaceId => _spaceIdentity.FullSpaceId;
    public string HostIdentityAccessibleName => _spaceIdentity.AccessibleName;
    public string HostIdentityIdAccessibleName => _spaceIdentity.IdAccessibleName;
    public string BackupDestinationParentLabel { get; }
    public string BackupDirectoryNameLabel { get; }
    public string ChooseFolderLabel { get; }
    public string BackupSearchPlaceholder { get; }
    public string RefreshBackupCandidatesLabel { get; }
    public string LoadMoreBackupCandidatesLabel { get; }
    public string NoOriginalCandidatesLabel { get; }
    public string SelectedOriginalsHeading { get; }
    public string NoSelectedOriginalsLabel { get; }
    public string ClearSelectedOriginalsLabel { get; }
    public string CreateBackupLabel { get; }
    public string CancelBackupLabel { get; }
    public string RestoreHeading { get; }
    public string RestoreDescription { get; }
    public string BackupManifestLabel { get; }
    public string ChooseManifestLabel { get; }
    public string InspectBackupHeading { get; }
    public string InspectBackupDescription { get; }
    public string InspectBackupLabel { get; }
    public string InspectCreatedBackupLabel { get; }
    public string OpenCreatedBackupFolderLabel { get; }
    public string InspectionOriginalsHeading { get; }
    public string InspectionOriginalsScopeLabel { get; }
    public IReadOnlyList<DataProtectionInspectionOriginalsScopeOption>
        InspectionOriginalsScopeOptions { get; }
    public string InspectionChecksHeading { get; }
    public string InspectionCaveatText { get; }
    public string InspectionOriginalsPreviousLabel { get; }
    public string InspectionOriginalsNextLabel { get; }
    public string RestoreTargetParentLabel { get; }
    public string RestoreTargetDirectoryNameLabel { get; }
    public string RestoreNewSpaceNameLabel { get; }
    public string RestoreCreationModeLabel { get; }
    public string PrepareRestoreLabel { get; }
    public string ReviewHeading { get; }
    public string RestoreConfirmationLabel { get; }
    public string CancelRestoreReviewLabel { get; }
    public string ApplyRestoreLabel { get; }
    public string OpenRestoredSpaceLabel { get; }
    public string OpenRestoredSpaceAccessibleName { get; }

    public IReadOnlyList<BackupIntentOption> BackupIntentOptions { get; }
    public IReadOnlyList<RestoreCreationModeOption> RestoreCreationModeOptions
    {
        get;
    }

    public ObservableCollection<BackupOriginalCandidateViewModel>
        BackupOriginalCandidates { get; } = [];

    public ObservableCollection<SelectedBackupOriginalViewModel>
        SelectedBackupOriginals { get; } = [];

    public ObservableCollection<DataProtectionInspectionCheckViewModel>
        InspectionChecks { get; } = [];

    public ObservableCollection<DataProtectionInspectionOriginalViewModel>
        InspectionOriginals { get; } = [];

    public IAsyncRelayCommand ChooseBackupDestinationCommand { get; }
    public IAsyncRelayCommand RefreshBackupCandidatesCommand { get; }
    public IAsyncRelayCommand LoadMoreBackupCandidatesCommand { get; }
    public IRelayCommand ClearSelectedOriginalsCommand { get; }
    public IAsyncRelayCommand CreateBackupCommand { get; }
    public IRelayCommand CancelBackupCommand { get; }
    public IAsyncRelayCommand ChooseBackupManifestCommand { get; }
    public IAsyncRelayCommand InspectBackupCommand { get; }
    public IAsyncRelayCommand InspectCreatedBackupCommand { get; }
    public IAsyncRelayCommand OpenCreatedBackupFolderCommand { get; }
    public IRelayCommand InspectionOriginalsPreviousCommand =>
        _inspectionPreviousOriginalsCommand;
    public IRelayCommand InspectionOriginalsNextCommand =>
        _inspectionNextOriginalsCommand;
    public IRelayCommand ReviewPreviousOriginalsCommand { get; }
    public IRelayCommand ReviewNextOriginalsCommand { get; }
    public IAsyncRelayCommand ChooseRestoreTargetParentCommand { get; }
    public IAsyncRelayCommand PrepareRestoreCommand { get; }
    public IAsyncRelayCommand CancelRestoreReviewCommand { get; }
    public IAsyncRelayCommand ApplyRestoreCommand { get; }
    public IAsyncRelayCommand OpenRestoredSpaceCommand { get; }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanEditInputs));
                NotifyPathAvailability();
                RaiseAvailabilityChanged();
            }
        }
    }

    public bool IsInspecting
    {
        get => _isInspecting;
        private set => SetProperty(ref _isInspecting, value);
    }

    public bool CanEditInputs => !IsBusy;

    public bool IsBackupCreating
    {
        get
        {
            lock (_backupCreationSync)
            {
                return _backupCreationCancellation is not null;
            }
        }
    }

    public bool CanCancelBackup
    {
        get
        {
            lock (_backupCreationSync)
            {
                return _backupCreationCancellation is
                    { IsCancellationRequested: false };
            }
        }
    }

    public BackupIntentOption? SelectedBackupIntent
    {
        get => _selectedBackupIntent;
        set
        {
            if (SetProperty(ref _selectedBackupIntent, value))
            {
                if (value?.Value != UserDataBackupIntent.SelectedOriginals)
                {
                    CancelBackupCandidateWork();
                }

                BackupOriginalsVisibility =
                    value?.Value == UserDataBackupIntent.SelectedOriginals
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                RaiseBackupRequestPreviewChanged();
                RaiseAvailabilityChanged();
            }
        }
    }

    public RestoreCreationModeOption? SelectedCreationMode
    {
        get => _selectedCreationMode;
        set
        {
            if (SetProperty(ref _selectedCreationMode, value))
            {
                InvalidateRestoreReview();
                RaiseAvailabilityChanged();
            }
        }
    }

    public string BackupDestinationParentDirectory
    {
        get => _backupDestinationParentDirectory;
        set
        {
            if (SetProperty(
                ref _backupDestinationParentDirectory,
                value))
            {
                unchecked { _backupDestinationRevision++; }
                RaiseAvailabilityChanged();
            }
        }
    }

    public string BackupDirectoryName
    {
        get => _backupDirectoryName;
        set
        {
            if (SetProperty(ref _backupDirectoryName, value))
            {
                RaiseAvailabilityChanged();
            }
        }
    }

    public string BackupSearchText
    {
        get => _backupSearchText;
        set
        {
            if (!SetProperty(ref _backupSearchText, value))
            {
                return;
            }

            _backupCandidatesQuery = null;
            _backupCandidatesQueryCurrent = false;
            _backupCandidatesNextOffset = null;
            BackupOriginalCandidates.Clear();
            BackupCandidatesPageText = string.Empty;
            BackupCandidatesEmptyVisibility = Visibility.Collapsed;
            LoadMoreBackupCandidatesVisibility = Visibility.Collapsed;
            CancelBackupCandidateWork();
            if (!string.IsNullOrEmpty(value))
            {
                SetBackupStatus(_strings.Get(
                    UiTextKey.DataProtectionSearchChangedRefreshRequired));
            }
        }
    }

    public string BackupStatusMessage
    {
        get => _backupStatusMessage;
        private set => SetProperty(ref _backupStatusMessage, value);
    }

    public string BackupCandidatesPageText
    {
        get => _backupCandidatesPageText;
        private set => SetProperty(ref _backupCandidatesPageText, value);
    }

    public string BackupManifestPath
    {
        get => _backupManifestPath;
        set
        {
            if (SetProperty(ref _backupManifestPath, value))
            {
                InvalidateRestoreReview();
                InvalidateBackupInspection(showInputChanged: true);
                RaiseAvailabilityChanged();
            }
        }
    }

    public string InspectionStatusMessage
    {
        get => _inspectionStatusMessage;
        private set
        {
            if (SetProperty(ref _inspectionStatusMessage, value))
                OnPropertyChanged(nameof(InspectionStatusVisibility));
        }
    }

    public string InspectionIdentityText
    {
        get => _inspectionIdentityText;
        private set
        {
            if (SetProperty(ref _inspectionIdentityText, value))
                OnPropertyChanged(nameof(InspectionResultAccessibleName));
        }
    }

    public string InspectionCompletenessText
    {
        get => _inspectionCompletenessText;
        private set => SetProperty(
            ref _inspectionCompletenessText,
            value);
    }

    public string InspectionOriginalsText
    {
        get => _inspectionOriginalsText;
        private set => SetProperty(ref _inspectionOriginalsText, value);
    }

    public string InspectionOriginalsEmptyText
    {
        get => _inspectionOriginalsEmptyText;
        private set => SetProperty(
            ref _inspectionOriginalsEmptyText,
            value);
    }

    public string InspectionOriginalsPageText
    {
        get => _inspectionOriginalsPageText;
        private set => SetProperty(
            ref _inspectionOriginalsPageText,
            value);
    }

    public string InspectionOriginalsScopeCountText
    {
        get => _inspectionOriginalsScopeCountText;
        private set => SetProperty(
            ref _inspectionOriginalsScopeCountText,
            value);
    }

    public DataProtectionInspectionOriginalsScopeOption?
        SelectedInspectionOriginalsScope
    {
        get => _selectedInspectionOriginalsScope;
        set
        {
            if (value is null
                || !SetProperty(
                    ref _selectedInspectionOriginalsScope,
                    value))
            {
                return;
            }

            _inspectionOriginalsPage = 0;
            RenderInspectionOriginalsPage();
        }
    }

    public string InspectionUiPreferencesCoverageText
    {
        get => _inspectionUiPreferencesCoverageText;
        private set
        {
            if (SetProperty(
                    ref _inspectionUiPreferencesCoverageText,
                    value))
            {
                OnPropertyChanged(
                    nameof(InspectionUiPreferencesCoverageVisibility));
            }
        }
    }

    public Visibility InspectionUiPreferencesCoverageVisibility =>
        string.IsNullOrWhiteSpace(InspectionUiPreferencesCoverageText)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public string InspectionChecksSummaryText
    {
        get => _inspectionChecksSummaryText;
        private set
        {
            if (SetProperty(ref _inspectionChecksSummaryText, value))
                OnPropertyChanged(nameof(InspectionResultAccessibleName));
        }
    }

    public Visibility InspectionStatusVisibility =>
        string.IsNullOrWhiteSpace(InspectionStatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public string OpenCreatedBackupFolderStatusMessage
    {
        get => _createdBackupFolderOpenStatusMessage;
        private set
        {
            if (SetProperty(
                    ref _createdBackupFolderOpenStatusMessage,
                    value))
            {
                OnPropertyChanged(
                    nameof(OpenCreatedBackupFolderStatusVisibility));
            }
        }
    }

    public Visibility OpenCreatedBackupFolderStatusVisibility =>
        string.IsNullOrWhiteSpace(OpenCreatedBackupFolderStatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility InspectionResultVisibility
    {
        get => _inspectionResultVisibility;
        private set => SetProperty(ref _inspectionResultVisibility, value);
    }

    public Visibility InspectionPreviousOriginalsVisibility
    {
        get => _inspectionPreviousOriginalsVisibility;
        private set => SetProperty(
            ref _inspectionPreviousOriginalsVisibility,
            value);
    }

    public Visibility InspectionNextOriginalsVisibility
    {
        get => _inspectionNextOriginalsVisibility;
        private set => SetProperty(
            ref _inspectionNextOriginalsVisibility,
            value);
    }

    public Visibility InspectionOriginalsEmptyVisibility
    {
        get => _inspectionOriginalsEmptyVisibility;
        private set => SetProperty(
            ref _inspectionOriginalsEmptyVisibility,
            value);
    }

    public string InspectionResultAccessibleName => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(
            UiTextKey.DataProtectionInspectResultAccessibleNameFormat),
        InspectionIdentityText,
        InspectionChecksSummaryText);

    public string RestoreTargetParentDirectory
    {
        get => _restoreTargetParentDirectory;
        set
        {
            if (SetProperty(ref _restoreTargetParentDirectory, value))
            {
                InvalidateRestoreReview();
                RaiseAvailabilityChanged();
            }
        }
    }

    public string RestoreTargetDirectoryName
    {
        get => _restoreTargetDirectoryName;
        set
        {
            if (SetProperty(ref _restoreTargetDirectoryName, value))
            {
                InvalidateRestoreReview();
                RaiseAvailabilityChanged();
            }
        }
    }

    public string RestoreNewSpaceDisplayName
    {
        get => _restoreNewSpaceDisplayName;
        set
        {
            if (SetProperty(ref _restoreNewSpaceDisplayName, value))
            {
                InvalidateRestoreReview();
                RaiseAvailabilityChanged();
            }
        }
    }

    public bool RestoreConfirmed
    {
        get => _restoreConfirmed;
        set
        {
            if (SetProperty(ref _restoreConfirmed, value))
            {
                OnPropertyChanged(nameof(CanApplyRestore));
            }
        }
    }

    public string RestoreStatusMessage
    {
        get => _restoreStatusMessage;
        private set => SetProperty(ref _restoreStatusMessage, value);
    }

    public string ReviewOmittedOnlyLabel =>
        _strings.Get(UiTextKey.DataProtectionInspectOriginalsScopeOmitted);

    public bool ReviewOmittedOnly
    {
        get => _reviewOmittedOnly;
        set
        {
            if (value == _reviewOmittedOnly)
                return;
            if (_restoreReview is null || IsBusy)
            {
                OnPropertyChanged();
                return;
            }

            _reviewOriginalsPage = 0;
            SetProperty(ref _reviewOmittedOnly, value);
            RenderReviewOriginals();
        }
    }

    public string ReviewOriginalsSummary
    {
        get => _reviewOriginalsSummary;
        private set => SetProperty(ref _reviewOriginalsSummary, value);
    }

    public string ReviewOriginalsPageText
    {
        get => _reviewOriginalsPageText;
        private set => SetProperty(ref _reviewOriginalsPageText, value);
    }

    public IReadOnlyList<DataProtectionInspectionOriginalViewModel> ReviewOriginals
    {
        get => _reviewOriginals;
        private set => SetProperty(ref _reviewOriginals, value);
    }

    public string RestoreReviewSummary
    {
        get => _restoreReviewSummary;
        private set => SetProperty(ref _restoreReviewSummary, value);
    }

    public string RestoreReviewTarget
    {
        get => _restoreReviewTarget;
        private set => SetProperty(ref _restoreReviewTarget, value);
    }

    public string RestoreWarningsText
    {
        get => _restoreWarningsText;
        private set => SetProperty(ref _restoreWarningsText, value);
    }

    public string RestoreAppliedText
    {
        get => _restoreAppliedText;
        private set => SetProperty(ref _restoreAppliedText, value);
    }

    public string RestoreOpenStatusMessage
    {
        get => _restoreOpenStatusMessage;
        private set
        {
            if (SetProperty(ref _restoreOpenStatusMessage, value))
            {
                RestoreOpenStatusVisibility =
                    value.Length > 0
                        ? Visibility.Visible
                        : Visibility.Collapsed;
            }
        }
    }

    public Visibility BackupOriginalsVisibility
    {
        get => _backupOriginalsVisibility;
        private set => SetProperty(ref _backupOriginalsVisibility, value);
    }

    public Visibility BackupCandidatesEmptyVisibility
    {
        get => _backupCandidatesEmptyVisibility;
        private set => SetProperty(ref _backupCandidatesEmptyVisibility, value);
    }

    public Visibility LoadMoreBackupCandidatesVisibility
    {
        get => _loadMoreBackupCandidatesVisibility;
        private set => SetProperty(ref _loadMoreBackupCandidatesVisibility, value);
    }

    public Visibility RestoreReviewVisibility
    {
        get => _restoreReviewVisibility;
        private set => SetProperty(ref _restoreReviewVisibility, value);
    }

    public Visibility RestoreWarningsVisibility
    {
        get => _restoreWarningsVisibility;
        private set => SetProperty(ref _restoreWarningsVisibility, value);
    }

    public Visibility RestoreAppliedVisibility
    {
        get => _restoreAppliedVisibility;
        private set => SetProperty(ref _restoreAppliedVisibility, value);
    }

    public Visibility RestoreOpenVisibility
    {
        get => _restoreOpenVisibility;
        private set => SetProperty(ref _restoreOpenVisibility, value);
    }

    public Visibility RestoreOpenStatusVisibility
    {
        get => _restoreOpenStatusVisibility;
        private set => SetProperty(ref _restoreOpenStatusVisibility, value);
    }

    public DataProtectionRestoreFailureSnapshot? LatestRestoreFailure
    {
        get => _latestRestoreFailure;
        private set => SetProperty(ref _latestRestoreFailure, value);
    }

    public int SelectedOriginalCount =>
        _selectedBackupOriginals.Count;

    public string SelectedOriginalCountText => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(UiTextKey.DataProtectionSelectedOriginalCountFormat),
        SelectedOriginalCount);

    public int BackupRequestOriginalCount =>
        SelectedBackupIntent?.Value
            == UserDataBackupIntent.SelectedOriginals
            ? SelectedOriginalCount
            : 0;

    public string BackupRequestScopeText => string.Format(
        CultureInfo.CurrentCulture,
        _backupRequestScopeFormat,
        SelectedBackupIntent?.Label
            ?? _strings.Get(UiTextKey.DataSpacesUnknownValue));

    public string BackupRequestOriginalCountText => string.Format(
        CultureInfo.CurrentCulture,
        _backupRequestOriginalCountFormat,
        BackupRequestOriginalCount);

    public bool CanClearSelectedOriginals =>
        !IsBusy && SelectedOriginalCount > 0;

    public Visibility NoSelectedOriginalsVisibility =>
        SelectedOriginalCount == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanCreateBackup =>
        !IsBusy
        && IsAbsolute(BackupDestinationParentDirectory)
        && !string.IsNullOrWhiteSpace(BackupDirectoryName)
        && SelectedBackupIntent?.Value is UserDataBackupIntent intent
        && (intent == UserDataBackupIntent.MetadataOnly
            || SelectedOriginalCount > 0);

    public bool CanInspectBackup =>
        !IsBusy
        && Volatile.Read(ref _inspectionViewActive) != 0
        && !string.IsNullOrWhiteSpace(BackupManifestPath);

    public bool CanInspectCreatedBackup =>
        !IsBusy
        && Volatile.Read(ref _inspectionViewActive) != 0
        && _createdBackupResult is not null;

    public bool IsOpeningCreatedBackupFolder
    {
        get
        {
            lock (_createdBackupFolderOpenSync)
            {
                return _isOpeningCreatedBackupFolder;
            }
        }
    }

    public bool CanOpenCreatedBackupFolder
    {
        get
        {
            if (IsBusy
                || Volatile.Read(ref _inspectionViewActive) == 0)
            {
                return false;
            }

            lock (_createdBackupFolderOpenSync)
            {
                return !_isOpeningCreatedBackupFolder
                    && _createdBackupFolderOpenTarget is { } target
                    && IsCreatedBackupFolderOpenTargetCurrentCore(
                        target);
            }
        }
    }

    public Visibility InspectCreatedBackupVisibility =>
        _createdBackupResult is null
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility OpenCreatedBackupFolderVisibility =>
        _createdBackupResult is null
            ? Visibility.Collapsed
            : Visibility.Visible;

    public string InspectCreatedBackupHelpText =>
        _createdBackupResult is { } created
            ? string.Format(
                CultureInfo.CurrentCulture,
                _inspectCreatedBackupAccessibleNameFormat,
                created.ManifestPath)
            : string.Empty;

    public string OpenCreatedBackupFolderHelpText =>
        _createdBackupResult is { } created
            ? string.Format(
                CultureInfo.CurrentCulture,
                _openCreatedBackupFolderAccessibleNameFormat,
                created.BackupDirectory)
            : string.Empty;

    public void SetInspectionViewActive(bool active)
    {
        Interlocked.Exchange(
            ref _inspectionViewActive,
            active ? 1 : 0);
        NotifyPathAvailability();
        if (!active)
        {
            _ = InvalidatePathPicker();
            _ = InvalidateCreatedBackupFolderOpenRequest(
                clearStatus: true);
        }
        OnPropertyChanged(nameof(CanInspectBackup));
        OnPropertyChanged(nameof(CanInspectCreatedBackup));
        OnPropertyChanged(nameof(CanOpenCreatedBackupFolder));
        InspectBackupCommand.NotifyCanExecuteChanged();
        InspectCreatedBackupCommand.NotifyCanExecuteChanged();
        OpenCreatedBackupFolderCommand.NotifyCanExecuteChanged();
    }

    public bool CanRefreshBackupCandidates =>
        !IsBusy
        && SelectedBackupIntent?.Value
            == UserDataBackupIntent.SelectedOriginals;

    public bool CanLoadMoreBackupCandidates =>
        !IsBusy
        && _backupCandidatesNextOffset is not null
        && SelectedBackupIntent?.Value
            == UserDataBackupIntent.SelectedOriginals;

    public bool CanPrepareRestore =>
        !IsBusy
        && File.Exists(BackupManifestPath)
        && IsAbsolute(RestoreTargetParentDirectory)
        && !string.IsNullOrWhiteSpace(RestoreTargetDirectoryName)
        && !string.IsNullOrWhiteSpace(RestoreNewSpaceDisplayName)
        && SelectedCreationMode is not null;

    public bool CanCancelRestoreReview => !IsBusy && _restoreReview is not null;

    public bool CanApplyRestore =>
        !IsBusy && _restoreReview is not null && RestoreConfirmed;

    public bool CanOpenRestoredSpace =>
        !IsBusy
        && !_isOpeningRestoredSpace
        && _restoreOpenTarget is { } target
        && IsRestoreOpenTargetCurrent(target);

    private enum PathInput { BackupDestination, RestoreParent, Manifest }

    private bool CanChoosePath() =>
        !IsBusy && Volatile.Read(ref _inspectionViewActive) != 0;

    private void NotifyPathAvailability()
    {
        ChooseBackupDestinationCommand.NotifyCanExecuteChanged();
        ChooseBackupManifestCommand.NotifyCanExecuteChanged();
        ChooseRestoreTargetParentCommand.NotifyCanExecuteChanged();
    }

    private Task InvalidatePathPicker()
    {
        var pending = _pathPickerCompletion;
        try
        {
            Interlocked.Exchange(ref _pathPicker, null)?.Cancel();
        }
        catch (ObjectDisposedException) { }
        catch (AggregateException) { }
        return pending;
    }

    private async Task ChoosePathAsync(PathInput input)
    {
        if (!CanChoosePath())
            return;

        bool backup = input == PathInput.BackupDestination;
        int InputRevision() => backup ? _backupDestinationRevision : _restoreInputRevision;
        int revision = InputRevision();
        using var cancellation = new CancellationTokenSource();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pathPickerCompletion = completion.Task;
        _pathPicker = cancellation;
        bool Current() => ReferenceEquals(Volatile.Read(ref _pathPicker), cancellation)
            && Volatile.Read(ref _inspectionViewActive) != 0
            && revision == InputRevision();

        try
        {
            IsBusy = true;
            if (!Current())
                return;

            string? choice = input == PathInput.Manifest
                ? await _filePathPicker.PickFileAsync(
                    _strings.Get(UiTextKey.DataProtectionChooseManifestTitle), [".json"], cancellation.Token)
                : await _folderPicker.PickFolderAsync(
                    _strings.Get(backup
                        ? UiTextKey.DataProtectionChooseBackupDestinationTitle
                        : UiTextKey.DataProtectionChooseRestoreTargetTitle),
                    cancellation.Token);
            if (!Current() || string.IsNullOrWhiteSpace(choice))
                return;

            if (backup)
            {
                if (ReferenceEquals(BackupStatusMessage, _backupPickerFailure))
                    BackupStatusMessage = string.Empty;
                _backupPickerFailure = null;
                BackupDestinationParentDirectory = choice;
            }
            else
            {
                if (ReferenceEquals(RestoreStatusMessage, _restorePickerFailure))
                    RestoreStatusMessage = string.Empty;
                _restorePickerFailure = null;
                if (input == PathInput.Manifest)
                    BackupManifestPath = choice;
                else
                    RestoreTargetParentDirectory = choice;
            }
        }
        catch (OperationCanceledException)
        {
            // An unfinished choice leaves the form and its review unchanged.
        }
        catch (Exception exception)
        {
            if (!Current())
                return;

            bool file = input == PathInput.Manifest;
            string message = FailureText(
                file ? UiTextKey.DataProtectionFilePickFailedFormat : UiTextKey.DataProtectionFolderPickFailedFormat,
                ErrorCode(exception, file ? "desktop.file_picker_failed" : "desktop.folder_picker_failed"));
            if (backup)
                BackupStatusMessage = _backupPickerFailure = message;
            else
                RestoreStatusMessage = _restorePickerFailure = message;
        }
        finally
        {
            Interlocked.CompareExchange(ref _pathPicker, null, cancellation);
            try
            {
                IsBusy = false;
            }
            finally
            {
                completion.TrySetResult();
            }
        }
    }

    private Task InspectBackupAsync() =>
        InspectBackupCoreAsync(expectedCreatedBackup: null);

    private async Task InspectBackupCoreAsync(
        UserDataBackupCreationResult? expectedCreatedBackup)
    {
        if (!CanInspectBackup)
            return;

        string manifestPath = BackupManifestPath.Trim();
        CancellationTokenSource operation = new();
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        long revision;
        lock (_inspectionSync)
        {
            revision = ++_inspectionRevision;
            _inspectionCancellation = operation;
            _inspectionCompletion = completion;
        }

        IMediaOperationLease? lease = null;
        CancellationToken inspectToken = default;
        try
        {
            IsBusy = true;
            IsInspecting = true;
            ClearInspectionResult();
            InspectionStatusMessage =
                _strings.Get(
                    UiTextKey.DataProtectionInspectInProgress);
            IMediaOperationLease acquired =
                _uiWrites.Begin(operation.Token);
            lease = acquired;
            inspectToken = acquired.CancellationToken;
            UserDataBackupInspection inspection =
                await Task.Run(
                    () => _backend.InspectBackupAsync(
                        manifestPath,
                        inspectToken),
                    inspectToken);
            if (!IsInspectionCurrent(revision, manifestPath))
                return;
            inspectToken.ThrowIfCancellationRequested();

            if (expectedCreatedBackup is not null
                && !MatchesCreatedBackup(
                    inspection,
                    expectedCreatedBackup))
            {
                ClearInspectionResult();
                InspectionStatusMessage =
                    _strings.Get(
                        UiTextKey
                            .DataProtectionInspectCreatedBackupChanged);
                return;
            }
            ApplyInspection(inspection);
            InspectionStatusMessage = string.Empty;
        }
        catch (OperationCanceledException)
        {
            if (IsInspectionCurrent(revision, manifestPath))
            {
                InspectionStatusMessage =
                    _strings.Get(
                        UiTextKey.DataProtectionInspectCancelled);
            }
        }
        catch (MediaOperationRejectedException)
        {
            if (IsInspectionCurrent(revision, manifestPath))
            {
                InspectionStatusMessage =
                    _strings.Get(
                        UiTextKey.DataProtectionInspectUnavailable);
            }
        }
        catch (Exception exception)
        {
            if (IsInspectionCurrent(revision, manifestPath))
            {
                InspectionStatusMessage =
                    operation.IsCancellationRequested
                    || inspectToken.IsCancellationRequested
                        ? _strings.Get(
                            UiTextKey.DataProtectionInspectCancelled)
                        : FailureText(
                            UiTextKey.DataProtectionInspectFailedFormat,
                            ErrorCode(exception, "backup.inspect_failed"));
            }
        }
        finally
        {
            try
            {
                if (lease is not null)
                    await lease.DisposeAsync();
            }
            finally
            {
                CompleteInspection(operation, completion);
            }
        }
    }

    private async Task InspectCreatedBackupAsync()
    {
        if (!CanInspectCreatedBackup
            || _createdBackupResult is not { } created)
        {
            return;
        }

        BackupManifestPath = created.ManifestPath;
        if (!ReferenceEquals(
                _createdBackupResult,
                created))
        {
            return;
        }
        await InspectBackupCoreAsync(created);
    }

    private async Task OpenCreatedBackupFolderAsync()
    {
        CreatedBackupFolderOpenTarget target;
        CancellationTokenSource cancellation;
        TaskCompletionSource completion;
        long operationGeneration;
        lock (_createdBackupFolderOpenSync)
        {
            if (IsBusy
                || Volatile.Read(ref _inspectionViewActive) == 0
                || _isOpeningCreatedBackupFolder
                || _createdBackupFolderOpenTarget is not { } current
                || !IsCreatedBackupFolderOpenTargetCurrentCore(
                    current))
            {
                return;
            }

            target = current;
            operationGeneration = checked(
                ++_createdBackupFolderOpenOperationGeneration);
            _isOpeningCreatedBackupFolder = true;
            cancellation = new CancellationTokenSource();
            _createdBackupFolderOpenCancellation = cancellation;
            completion = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _createdBackupFolderOpenCompletion = completion;
        }

        OpenCreatedBackupFolderStatusMessage =
            _strings.Get(
                UiTextKey.DataProtectionOpenCreatedBackupFolderInProgress);
        NotifyCreatedBackupFolderOpenStateChanged();
        bool cleared = false;
        try
        {
            CreatedBackupFolderOpenResult? opened =
                await _createdBackupFolderOpener.OpenAsync(
                    target.CreatedResult,
                    cancellation.Token);
            if (!IsCreatedBackupFolderOpenRequestCurrent(
                    target,
                    operationGeneration,
                    cancellation))
            {
                return;
            }

            OpenCreatedBackupFolderStatusMessage = opened is null
                ? FailureText(
                    UiTextKey
                        .DataProtectionOpenCreatedBackupFolderFailedFormat,
                    "backup_folder.open_failed")
                : opened.Outcome switch
                {
                    CreatedBackupFolderOpenOutcome.Requested =>
                        string.Format(
                            CultureInfo.CurrentCulture,
                            _strings.Get(
                                UiTextKey
                                    .DataProtectionOpenCreatedBackupFolderRequestedFormat),
                            target.CreatedResult.BackupDirectory),
                    CreatedBackupFolderOpenOutcome.Unavailable =>
                        FailureText(
                            UiTextKey
                                .DataProtectionOpenCreatedBackupFolderUnavailableFormat,
                            opened.FailureCode
                                ?? _strings.Get(
                                    UiTextKey.DataSpacesUnknownValue)),
                    CreatedBackupFolderOpenOutcome.Rejected =>
                        FailureText(
                            UiTextKey
                                .DataProtectionOpenCreatedBackupFolderRejectedFormat,
                            opened.FailureCode
                                ?? _strings.Get(
                                    UiTextKey.DataSpacesUnknownValue)),
                    CreatedBackupFolderOpenOutcome.Failed =>
                        FailureText(
                            UiTextKey
                                .DataProtectionOpenCreatedBackupFolderFailedFormat,
                            opened.FailureCode
                                ?? _strings.Get(
                                    UiTextKey.DataSpacesUnknownValue)),
                    _ => FailureText(
                        UiTextKey
                            .DataProtectionOpenCreatedBackupFolderFailedFormat,
                        "backup_folder.open_failed")
                };
        }
        catch (OperationCanceledException)
            when (cancellation.IsCancellationRequested)
        {
            // A changed result, navigation, or shutdown invalidated this
            // request. Its completion must not publish into a later view.
        }
        catch (Exception exception)
        {
            if (IsCreatedBackupFolderOpenRequestCurrent(
                    target,
                    operationGeneration,
                    cancellation))
            {
                OpenCreatedBackupFolderStatusMessage = FailureText(
                    UiTextKey
                        .DataProtectionOpenCreatedBackupFolderFailedFormat,
                    ErrorCode(
                        exception,
                        "backup_folder.open_failed"));
            }
        }
        finally
        {
            try
            {
                lock (_createdBackupFolderOpenSync)
                {
                    if (ReferenceEquals(
                            _createdBackupFolderOpenCancellation,
                            cancellation))
                    {
                        _createdBackupFolderOpenCancellation = null;
                        _isOpeningCreatedBackupFolder = false;
                        cleared = true;
                    }
                }
            }
            finally
            {
                try
                {
                    cancellation.Dispose();
                }
                finally
                {
                    try
                    {
                        if (cleared)
                        {
                            NotifyCreatedBackupFolderOpenStateChanged();
                        }
                    }
                    finally
                    {
                        try
                        {
                            completion.TrySetResult();
                        }
                        finally
                        {
                            lock (_createdBackupFolderOpenSync)
                            {
                                if (cleared
                                    && ReferenceEquals(
                                        _createdBackupFolderOpenCompletion,
                                        completion))
                                {
                                    _createdBackupFolderOpenCompletion =
                                        null;
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    private bool IsCreatedBackupFolderOpenRequestCurrent(
        CreatedBackupFolderOpenTarget target,
        long operationGeneration,
        CancellationTokenSource cancellation)
    {
        lock (_createdBackupFolderOpenSync)
        {
            return Volatile.Read(ref _inspectionViewActive) != 0
                && operationGeneration
                    == _createdBackupFolderOpenOperationGeneration
                && ReferenceEquals(
                    _createdBackupFolderOpenCancellation,
                    cancellation)
                && !cancellation.IsCancellationRequested
                && !cancellation.Token.IsCancellationRequested
                && IsCreatedBackupFolderOpenTargetCurrentCore(target);
        }
    }

    private bool IsCreatedBackupFolderOpenTargetCurrentCore(
        CreatedBackupFolderOpenTarget target) =>
        ReferenceEquals(_createdBackupFolderOpenTarget, target)
        && target.Generation
            == _createdBackupFolderOpenTargetGeneration
        && ReferenceEquals(target.HostIdentity, _hostIdentity)
        && ReferenceEquals(target.CreatedResult, _createdBackupResult)
        && CreatedBackupFolderIdentity.MatchesCurrentHost(
            target.CreatedResult.Manifest,
            target.HostIdentity);

    private Task InvalidateCreatedBackupFolderOpenRequest(
        bool clearStatus)
    {
        CancellationTokenSource? cancellation;
        Task completion;
        lock (_createdBackupFolderOpenSync)
        {
            _createdBackupFolderOpenOperationGeneration =
                checked(_createdBackupFolderOpenOperationGeneration + 1);
            cancellation = _createdBackupFolderOpenCancellation;
            completion = _createdBackupFolderOpenCompletion?.Task
                ?? Task.CompletedTask;
        }

        if (cancellation is not null)
        {
            try
            {
                cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (AggregateException)
            {
            }
        }

        if (clearStatus)
        {
            OpenCreatedBackupFolderStatusMessage = string.Empty;
        }

        return completion;
    }

    private void NotifyCreatedBackupFolderOpenStateChanged()
    {
        OnPropertyChanged(nameof(IsOpeningCreatedBackupFolder));
        OnPropertyChanged(nameof(CanOpenCreatedBackupFolder));
        OpenCreatedBackupFolderCommand.NotifyCanExecuteChanged();
    }

    private static bool MatchesCreatedBackup(
        UserDataBackupInspection inspection,
        UserDataBackupCreationResult created) =>
        inspection.Manifest.BackupId
            == created.Manifest.BackupId
        && StringComparer.OrdinalIgnoreCase.Equals(
            inspection.ManifestSha256,
            created.ManifestSha256);

    private bool IsInspectionCurrent(long revision, string manifestPath) =>
        revision == Volatile.Read(ref _inspectionRevision)
        && Volatile.Read(ref _inspectionViewActive) != 0
        && StringComparer.Ordinal.Equals(
            BackupManifestPath.Trim(),
            manifestPath);

    private void ApplyInspection(UserDataBackupInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        InspectionChecks.Clear();
        int verified = 0;
        bool hasUiPreferencesCheck = false;
        bool uiPreferencesIncomplete = false;
        foreach (UserDataBackupCheckResult check in inspection.Checks)
        {
            if (StringComparer.Ordinal.Equals(check.Name, "ui_preferences"))
            {
                hasUiPreferencesCheck = true;
                uiPreferencesIncomplete |= !check.Passed;
            }
            string name = InspectionCheckName(check.Name);
            (string status, bool isVerified) =
                InspectionCheckStatus(
                    check,
                    inspection.Manifest);
            string accessible = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.DataProtectionInspectCheckFormat),
                name,
                status);
            InspectionChecks.Add(
                new(name, isVerified, status, accessible));
            if (isVerified)
                verified++;
        }

        int notVerified = InspectionChecks.Count - verified;
        InspectionChecksSummaryText = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.DataProtectionInspectChecksSummaryFormat),
            verified,
            notVerified);
        InspectionIdentityText = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.DataProtectionInspectIdentityFormat),
            inspection.Manifest.BackupId.ToString("D"),
            inspection.Manifest.CreatedAtUtc
                .ToUniversalTime()
                .ToString(
                    "yyyy-MM-dd HH:mm:ss 'UTC'",
                    CultureInfo.InvariantCulture),
            InspectionSourceText(inspection.Manifest),
            inspection.ManifestPath,
            inspection.ManifestSha256);
        InspectionCompletenessText = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.DataProtectionInspectCompletenessFormat),
            InspectionCompletenessLabel(
                inspection.Manifest.Completeness));
        InspectionOriginalsText = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.DataProtectionInspectOriginalsFormat),
            inspection.Manifest.Originals?.Length ?? 0,
            inspection.Manifest.OriginalIssues?.Length ?? 0);
        SetInspectionOriginals(inspection.Manifest);
        InspectionUiPreferencesCoverageText =
            !hasUiPreferencesCheck || uiPreferencesIncomplete
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.DataProtectionInspectCheckFormat),
                    InspectionCheckName("ui_preferences"),
                    _strings.Get(
                        UiTextKey.DataProtectionInspectCheckUnavailable))
                : string.Empty;
        InspectionResultVisibility = Visibility.Visible;
    }

    private string InspectionSourceText(UserDataBackupManifest manifest)
    {
        if (StringComparer.Ordinal.Equals(
                manifest.SourceSpaceState,
                "legacy-unassigned"))
        {
            return _strings.Get(
                UiTextKey.DataProtectionInspectSourceLegacy);
        }
        if (StringComparer.Ordinal.Equals(
                manifest.SourceSpaceState,
                "assigned")
            && Guid.TryParse(manifest.SourceSpaceId, out Guid sourceId)
            && sourceId != Guid.Empty)
        {
            return string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.DataProtectionInspectSourceAssignedFormat),
                sourceId.ToString("D"));
        }

        return _strings.Get(
            UiTextKey.DataProtectionInspectSourceUnknown);
    }

    private string InspectionCompletenessLabel(string completeness) =>
        _strings.Get(completeness switch
        {
            UserDataBackupCompleteness.CompletePersistentMetadata =>
                UiTextKey.DataProtectionInspectCompletenessMetadataOnly,
            UserDataBackupCompleteness.PartialPersistentMetadata =>
                UiTextKey.DataProtectionInspectCompletenessMetadataPartial,
            UserDataBackupCompleteness.PartialWithOriginals =>
                UiTextKey.DataProtectionInspectCompletenessOriginalsPartial,
            UserDataBackupCompleteness.CompleteWithOriginals =>
                UiTextKey.DataProtectionInspectCompletenessOriginalsComplete,
            _ => UiTextKey.DataProtectionInspectCompletenessUnknown
        });

    private bool CanShowPreviousInspectionOriginalsPage =>
        _inspectionOriginalsPage > 0;

    private bool CanShowNextInspectionOriginalsPage =>
        ((long)_inspectionOriginalsPage + 1)
            * InspectionOriginalsPageSize
        < SelectedInspectionOriginalCount;

    private DataProtectionInspectionOriginalsScope
        SelectedInspectionOriginalsScopeValue =>
        _selectedInspectionOriginalsScope?.Value
        ?? DataProtectionInspectionOriginalsScope.All;

    private long SelectedInspectionOriginalCount =>
        SelectedInspectionOriginalsScopeValue
            == DataProtectionInspectionOriginalsScope.Omitted
            ? _inspectionOriginalIssues.Length
            : (long)_inspectionOriginalMembers.Length
                + _inspectionOriginalIssues.Length;

    private static UserDataBackupOriginalMember[] OrderedOriginalMembers(
        UserDataBackupManifest manifest) =>
        [.. (manifest.Originals ?? [])
            .OrderBy(original => original.RootKey, StringComparer.Ordinal)
            .ThenBy(original => original.RelativePath, StringComparer.Ordinal)
            .ThenBy(original => original.Sha256, StringComparer.Ordinal)];

    private static UserDataBackupOriginalIssue[] OrderedOriginalIssues(
        UserDataBackupManifest manifest) =>
        [.. (manifest.OriginalIssues ?? [])
            .OrderBy(issue => issue.RootKey, StringComparer.Ordinal)
            .ThenBy(issue => issue.RelativePath, StringComparer.Ordinal)
            .ThenBy(issue => issue.Code, StringComparer.Ordinal)];

    private void SetInspectionOriginals(UserDataBackupManifest manifest)
    {
        _inspectionOriginalMembers = OrderedOriginalMembers(manifest);
        _inspectionOriginalIssues = OrderedOriginalIssues(manifest);
        _selectedInspectionOriginalsScope =
            InspectionOriginalsScopeOptions[0];
        OnPropertyChanged(
            nameof(SelectedInspectionOriginalsScope));
        _inspectionOriginalsPage = 0;
        RenderInspectionOriginalsPage();
    }

    private void ShowPreviousInspectionOriginalsPage()
    {
        if (!CanShowPreviousInspectionOriginalsPage)
            return;

        _inspectionOriginalsPage--;
        RenderInspectionOriginalsPage();
    }

    private void ShowNextInspectionOriginalsPage()
    {
        if (!CanShowNextInspectionOriginalsPage)
            return;

        _inspectionOriginalsPage++;
        RenderInspectionOriginalsPage();
    }

    private void RenderInspectionOriginalsPage()
    {
        InspectionOriginals.Clear();
        bool omittedOnly =
            SelectedInspectionOriginalsScopeValue
                == DataProtectionInspectionOriginalsScope.Omitted;
        long total = SelectedInspectionOriginalCount;
        if (total == 0)
        {
            InspectionOriginalsEmptyText =
                omittedOnly
                    ? _inspectionOriginalsOmittedEmptyMessage
                    : _inspectionOriginalsEmptyMessage;
            InspectionOriginalsPageText = string.Empty;
            InspectionOriginalsScopeCountText = omittedOnly
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    _inspectionOriginalsScopeOmittedFormat,
                    0)
                : string.Format(
                    CultureInfo.CurrentCulture,
                    _inspectionOriginalsScopeAllFormat,
                    _inspectionOriginalMembers.Length,
                    _inspectionOriginalIssues.Length);
            InspectionPreviousOriginalsVisibility = Visibility.Collapsed;
            InspectionNextOriginalsVisibility = Visibility.Collapsed;
            InspectionOriginalsEmptyVisibility = Visibility.Visible;
            RefreshInspectionOriginalsCommands();
            return;
        }

        long start = (long)_inspectionOriginalsPage
            * InspectionOriginalsPageSize;
        if (start < 0 || start >= total)
        {
            _inspectionOriginalsPage = 0;
            start = 0;
        }
        long endExclusive = Math.Min(
            start + InspectionOriginalsPageSize,
            total);
        foreach (var row in ProjectOriginalPage(
            _inspectionOriginalMembers, _inspectionOriginalIssues,
            omittedOnly, start, endExclusive))
        {
            InspectionOriginals.Add(row);
        }

        InspectionOriginalsPageText = string.Format(
            CultureInfo.CurrentCulture,
            omittedOnly
                ? _inspectionOriginalsOmittedPageFormat
                : _inspectionOriginalsPageFormat,
            start + 1,
            endExclusive,
            total);
        InspectionOriginalsScopeCountText = omittedOnly
            ? string.Format(
                CultureInfo.CurrentCulture,
                _inspectionOriginalsScopeOmittedFormat,
                _inspectionOriginalIssues.Length)
            : string.Format(
                CultureInfo.CurrentCulture,
                _inspectionOriginalsScopeAllFormat,
                _inspectionOriginalMembers.Length,
                _inspectionOriginalIssues.Length);
        InspectionOriginalsEmptyText = string.Empty;
        InspectionOriginalsEmptyVisibility = Visibility.Collapsed;
        InspectionPreviousOriginalsVisibility =
            CanShowPreviousInspectionOriginalsPage
                ? Visibility.Visible
                : Visibility.Collapsed;
        InspectionNextOriginalsVisibility =
            CanShowNextInspectionOriginalsPage
                ? Visibility.Visible
                : Visibility.Collapsed;
        RefreshInspectionOriginalsCommands();
    }

    private IEnumerable<DataProtectionInspectionOriginalViewModel> ProjectOriginalPage(
        UserDataBackupOriginalMember[] members,
        UserDataBackupOriginalIssue[] issues,
        bool omittedOnly,
        long start,
        long endExclusive)
    {
        int included = omittedOnly ? 0 : members.Length;
        for (long index = start; index < endExclusive; index++)
        {
            yield return index < included
                ? ProjectInspectionOriginal(members[(int)index])
                : ProjectInspectionOriginal(issues[(int)(index - included)]);
        }
    }

    private DataProtectionInspectionOriginalViewModel
        ProjectInspectionOriginal(
            UserDataBackupOriginalMember original)
    {
        string rootKey = string.Format(
            CultureInfo.CurrentCulture,
            _inspectionRootFormat,
            original.RootKey);
        string relativePath = string.Format(
            CultureInfo.CurrentCulture,
            _inspectionRelativePathFormat,
            original.RelativePath);
        string details = string.Format(
            CultureInfo.CurrentCulture,
            _inspectionIncludedDetailsFormat,
            original.ByteLength,
            original.Sha256,
            string.IsNullOrWhiteSpace(original.Version)
                ? _inspectionUnknownVersion
                : original.Version);
        return CreateInspectionOriginal(
            _inspectionIncludedStatus,
            rootKey,
            relativePath,
            details);
    }

    private DataProtectionInspectionOriginalViewModel
        ProjectInspectionOriginal(
            UserDataBackupOriginalIssue issue)
    {
        string rootKey = string.Format(
            CultureInfo.CurrentCulture,
            _inspectionRootFormat,
            issue.RootKey);
        string relativePath = string.Format(
            CultureInfo.CurrentCulture,
            _inspectionRelativePathFormat,
            issue.RelativePath);
        string details = string.Format(
            CultureInfo.CurrentCulture,
            _inspectionOmittedDetailsFormat,
            issue.Code);
        return CreateInspectionOriginal(
            _inspectionOmittedStatus,
            rootKey,
            relativePath,
            details);
    }

    private DataProtectionInspectionOriginalViewModel
        CreateInspectionOriginal(
            string status,
            string rootKey,
            string relativePath,
            string details)
    {
        string accessible = string.Format(
            CultureInfo.CurrentCulture,
            _inspectionOriginalAccessibleNameFormat,
            status,
            rootKey,
            relativePath,
            details);
        return new(
            status,
            rootKey,
            relativePath,
            details,
            accessible);
    }

    private void RefreshInspectionOriginalsCommands()
    {
        _inspectionPreviousOriginalsCommand.NotifyCanExecuteChanged();
        _inspectionNextOriginalsCommand.NotifyCanExecuteChanged();
    }

    private (string Status, bool Verified) InspectionCheckStatus(
        UserDataBackupCheckResult check,
        UserDataBackupManifest manifest)
    {
        if (!check.Passed)
        {
            return (
                _strings.Get(
                    StringComparer.Ordinal.Equals(
                        check.Name,
                        "ui_preferences")
                        ? UiTextKey.DataProtectionInspectCheckUnavailable
                        : UiTextKey.DataProtectionInspectCheckFailed),
                false);
        }
        if (StringComparer.Ordinal.Equals(check.Name, "originals")
            && (manifest.Originals?.Length ?? 0) == 0)
        {
            return (
                _strings.Get(
                    UiTextKey.DataProtectionInspectCheckNoOriginals),
                false);
        }

        return (
            _strings.Get(
                UiTextKey.DataProtectionInspectCheckPassed),
            true);
    }

    private string InspectionCheckName(string name) =>
        _strings.Get(name switch
        {
            "manifest_sha256" =>
                UiTextKey.DataProtectionInspectCheckManifestSha256,
            "database_sha256" =>
                UiTextKey.DataProtectionInspectCheckDatabaseSha256,
            "database_catalog" =>
                UiTextKey.DataProtectionInspectCheckDatabaseCatalog,
            "integrity_check" =>
                UiTextKey.DataProtectionInspectCheckIntegrity,
            "foreign_key_check" =>
                UiTextKey.DataProtectionInspectCheckForeignKey,
            "ui_preferences" =>
                UiTextKey.DataProtectionInspectCheckUiPreferences,
            "durable_members" =>
                UiTextKey.DataProtectionInspectCheckDurableMembers,
            "originals" =>
                UiTextKey.DataProtectionInspectCheckOriginals,
            _ => UiTextKey.DataProtectionInspectCheckOther
        });

    private void CompleteInspection(
        CancellationTokenSource operation,
        TaskCompletionSource completion)
    {
        bool current;
        lock (_inspectionSync)
        {
            current = ReferenceEquals(
                _inspectionCancellation,
                operation);
            if (current)
                _inspectionCancellation = null;
        }

        try
        {
            if (current)
            {
                try
                {
                    IsInspecting = false;
                }
                finally
                {
                    try
                    {
                        IsBusy = false;
                    }
                    finally
                    {
                        RaiseAvailabilityChanged();
                    }
                }
            }
        }
        finally
        {
            try
            {
                operation.Dispose();
            }
            finally
            {
                try
                {
                    completion.TrySetResult();
                }
                finally
                {
                    lock (_inspectionSync)
                    {
                        if (current
                            && ReferenceEquals(
                                _inspectionCompletion,
                                completion))
                        {
                            _inspectionCompletion = null;
                        }
                    }
                }
            }
        }
    }

    private Task BeginInvalidateBackupInspection(bool showInputChanged)
    {
        CancellationTokenSource? active;
        Task completion;
        bool hadInspection;
        lock (_inspectionSync)
        {
            _inspectionRevision++;
            active = _inspectionCancellation;
            completion = _inspectionCompletion?.Task
                ?? Task.CompletedTask;
            hadInspection = active is not null
                || _inspectionCompletion is not null
                || InspectionResultVisibility == Visibility.Visible
                || !string.IsNullOrWhiteSpace(InspectionStatusMessage);
        }

        Exception? cancellationFailure = null;
        if (active is not null)
        {
            try
            {
                active.Cancel();
            }
            catch (Exception exception)
            {
                cancellationFailure = exception;
            }
        }

        try
        {
            ClearInspectionResult();
            InspectionStatusMessage = cancellationFailure is not null
                ? FailureText(
                    UiTextKey.DataProtectionInspectFailedFormat,
                    ErrorCode(
                        cancellationFailure,
                        "backup.inspect_cancel_failed"))
                : showInputChanged && hadInspection
                    ? _strings.Get(
                        UiTextKey.DataProtectionInspectInputChanged)
                    : string.Empty;
        }
        catch (Exception)
        {
            // UI binding failures must not prevent the captured inspection
            // completion from being awaited by navigation or shutdown.
        }
        return completion;
    }

    private void InvalidateBackupInspection(bool showInputChanged)
    {
        _ = BeginInvalidateBackupInspection(showInputChanged);
    }

    private void ClearInspectionResult()
    {
        InspectionChecks.Clear();
        InspectionOriginals.Clear();
        _inspectionOriginalMembers = [];
        _inspectionOriginalIssues = [];
        _inspectionOriginalsPage = 0;
        if (InspectionOriginalsScopeOptions.Count > 0)
        {
            _selectedInspectionOriginalsScope =
                InspectionOriginalsScopeOptions[0];
            OnPropertyChanged(
                nameof(SelectedInspectionOriginalsScope));
        }
        InspectionIdentityText = string.Empty;
        InspectionCompletenessText = string.Empty;
        InspectionOriginalsText = string.Empty;
        InspectionOriginalsEmptyText = string.Empty;
        InspectionOriginalsPageText = string.Empty;
        InspectionOriginalsScopeCountText = string.Empty;
        InspectionUiPreferencesCoverageText = string.Empty;
        InspectionChecksSummaryText = string.Empty;
        InspectionPreviousOriginalsVisibility = Visibility.Collapsed;
        InspectionNextOriginalsVisibility = Visibility.Collapsed;
        InspectionOriginalsEmptyVisibility = Visibility.Collapsed;
        InspectionResultVisibility = Visibility.Collapsed;
        RefreshInspectionOriginalsCommands();
    }

    private Task RefreshBackupCandidatesAsync() =>
        LoadBackupCandidatesAsync(reset: true);

    private Task LoadMoreBackupCandidatesAsync() =>
        LoadBackupCandidatesAsync(reset: false);

    private Task LoadBackupCandidatesAsync(bool reset) =>
        LoadBackupCandidatesCoreAsync(reset);

    private async Task LoadBackupCandidatesCoreAsync(bool reset)
    {
        if (IsBusy
            || SelectedBackupIntent?.Value
                != UserDataBackupIntent.SelectedOriginals)
        {
            return;
        }

        string? query = NormalizeBackupSearchText(BackupSearchText);
        int offset = 0;
        if (!reset)
        {
            if (_backupCandidatesNextOffset is not int nextOffset
                || !_backupCandidatesQueryCurrent
                || !StringComparer.Ordinal.Equals(
                    _backupCandidatesQuery,
                    query))
            {
                return;
            }

            offset = nextOffset;
        }

        var operationCompletion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _backupCandidateLoadTask = operationCompletion.Task;
        var cancellation = new CancellationTokenSource();
        CancellationTokenSource? previous = Interlocked.Exchange(
            ref _backupCandidateCancellation,
            cancellation);
        previous?.Cancel();
        long generation = Interlocked.Increment(
            ref _backupCandidateGeneration);
        if (reset)
        {
            _backupCandidatesQuery = null;
            _backupCandidatesQueryCurrent = false;
            _backupCandidatesNextOffset = null;
            BackupOriginalCandidates.Clear();
            BackupCandidatesPageText = string.Empty;
            BackupCandidatesEmptyVisibility = Visibility.Collapsed;
            LoadMoreBackupCandidatesVisibility = Visibility.Collapsed;
        }

        IsBusy = true;
        try
        {
            UserDataBackupOriginalCandidatePage page =
                await _backend.SearchOriginalCandidatesAsync(
                    new UserDataBackupOriginalCandidateRequest(
                        query,
                        LibraryMediaFilter.All,
                        offset,
                        UserDataBackupOriginalCandidateLimits.DefaultPageSize),
                    cancellation.Token);
            if (!IsBackupCandidateRequestCurrent(
                    generation,
                    query,
                    cancellation.Token))
            {
                return;
            }

            if (reset)
            {
                BackupOriginalCandidates.Clear();
            }

            var visibleAssetIds = BackupOriginalCandidates
                .Select(item => item.AssetId)
                .ToHashSet();
            foreach (UserDataBackupOriginalCandidate candidate in page.Items)
            {
                if (!visibleAssetIds.Add(candidate.AssetId))
                {
                    continue;
                }

                BackupOriginalCandidates.Add(
                    new BackupOriginalCandidateViewModel(
                        candidate,
                        _selectedBackupOriginals.ContainsKey(
                            candidate.AssetId),
                        BackupSelectionChanged));
            }

            _backupCandidatesQuery = query;
            _backupCandidatesQueryCurrent = true;
            _backupCandidatesNextOffset = page.NextOffset;
            BackupCandidatesPageText = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.DataProtectionCandidatesPageFormat),
                BackupOriginalCandidates.Count,
                page.TotalCount);
            BackupCandidatesEmptyVisibility =
                BackupOriginalCandidates.Count == 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            LoadMoreBackupCandidatesVisibility =
                page.NextOffset is null
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            RefreshSelectedOriginalState();
            RaiseAvailabilityChanged();
        }
        catch (OperationCanceledException)
        {
            if (IsBackupCandidateRequestCurrent(
                    generation,
                    query,
                    cancellation.Token))
            {
                SetBackupStatus(
                    _strings.Get(UiTextKey.DataSpacesOperationCancelled));
            }
        }
        catch (Exception exception)
        {
            if (IsBackupCandidateRequestCurrent(
                    generation,
                    query,
                    cancellation.Token))
            {
                SetBackupStatus(FailureText(
                    UiTextKey.DataProtectionCandidateLoadFailedFormat,
                    ErrorCode(exception, "backup.originals.load_failed")));
            }
        }
        finally
        {
            Interlocked.CompareExchange(
                ref _backupCandidateCancellation,
                null,
                cancellation);
            cancellation.Dispose();
            IsBusy = false;
            operationCompletion.TrySetResult();
            if (ReferenceEquals(
                    _backupCandidateLoadTask,
                    operationCompletion.Task))
            {
                _backupCandidateLoadTask = null;
            }
        }
    }

    private bool IsBackupCandidateRequestCurrent(
        long generation,
        string? query,
        CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && generation
            == Volatile.Read(ref _backupCandidateGeneration)
        && StringComparer.Ordinal.Equals(
            NormalizeBackupSearchText(BackupSearchText),
            query)
        && SelectedBackupIntent?.Value
            == UserDataBackupIntent.SelectedOriginals;

    private static string? NormalizeBackupSearchText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void CancelBackupCandidateWork() =>
        _backupCandidateCancellation?.Cancel();

    private void BackupSelectionChanged(
        BackupOriginalCandidateViewModel candidate,
        bool selected)
    {
        if (_synchronizingBackupSelection)
        {
            return;
        }

        if (!IsBackupSelectionRowCurrent(candidate))
        {
            candidate.SynchronizeSelection(
                _selectedBackupOriginals.ContainsKey(candidate.AssetId));
            return;
        }

        if (selected)
        {
            if (!_selectedBackupOriginals.ContainsKey(candidate.AssetId)
                && _selectedBackupOriginals.Count
                    >= UserDataBackupOriginalCandidateLimits
                        .MaximumSelectedAssets)
            {
                candidate.SynchronizeSelection(selected: false);
                SetBackupStatus(string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.DataProtectionSelectedOriginalLimitFormat),
                    UserDataBackupOriginalCandidateLimits
                        .MaximumSelectedAssets));
                return;
            }

            _selectedBackupOriginals[candidate.AssetId] =
                candidate.Candidate;
            if (!_selectedBackupOriginalRows.ContainsKey(
                    candidate.AssetId))
            {
                AddSelectedOriginalRow(candidate.Candidate);
            }
        }
        else
        {
            if (_selectedBackupOriginals.Remove(candidate.AssetId)
                && _selectedBackupOriginalRows.Remove(
                    candidate.AssetId,
                    out SelectedBackupOriginalViewModel? row))
            {
                SelectedBackupOriginals.Remove(row);
            }
        }

        RefreshSelectedOriginalState();
    }

    private bool IsBackupSelectionRowCurrent(
        BackupOriginalCandidateViewModel candidate) =>
        !IsBusy
        && BackupOriginalCandidates.Contains(candidate)
        && _backupCandidatesQueryCurrent
        && StringComparer.Ordinal.Equals(
            NormalizeBackupSearchText(BackupSearchText),
            _backupCandidatesQuery)
        && SelectedBackupIntent?.Value
            == UserDataBackupIntent.SelectedOriginals;

    private void RemoveSelectedOriginal(Guid assetId)
    {
        if (IsBusy
            || !_selectedBackupOriginals.Remove(assetId))
        {
            return;
        }

        if (_selectedBackupOriginalRows.Remove(
                assetId,
                out SelectedBackupOriginalViewModel? row))
        {
            SelectedBackupOriginals.Remove(row);
        }
        SynchronizeVisibleSelection(assetId, selected: false);
        RefreshSelectedOriginalState();
    }

    private void ClearSelectedOriginals()
    {
        if (IsBusy || _selectedBackupOriginals.Count == 0)
        {
            return;
        }

        _selectedBackupOriginals.Clear();
        _selectedBackupOriginalRows.Clear();
        SelectedBackupOriginals.Clear();
        foreach (BackupOriginalCandidateViewModel candidate
                 in BackupOriginalCandidates)
        {
            candidate.SynchronizeSelection(selected: false);
        }

        RefreshSelectedOriginalState();
    }

    private void SynchronizeVisibleSelection(Guid assetId, bool selected)
    {
        _synchronizingBackupSelection = true;
        try
        {
            foreach (BackupOriginalCandidateViewModel candidate
                     in BackupOriginalCandidates.Where(
                         item => item.AssetId == assetId))
            {
                candidate.SynchronizeSelection(selected);
            }
        }
        finally
        {
            _synchronizingBackupSelection = false;
        }
    }

    private void RefreshSelectedOriginalState()
    {
        OnPropertyChanged(nameof(SelectedOriginalCount));
        OnPropertyChanged(nameof(SelectedOriginalCountText));
        OnPropertyChanged(nameof(CanClearSelectedOriginals));
        OnPropertyChanged(nameof(NoSelectedOriginalsVisibility));
        ClearSelectedOriginalsCommand.NotifyCanExecuteChanged();
        RaiseBackupRequestPreviewChanged();
        RaiseAvailabilityChanged();
    }

    private void AddSelectedOriginalRow(
        UserDataBackupOriginalCandidate candidate)
    {
        string summary = CreateCandidateSummary(candidate);
        var row = new SelectedBackupOriginalViewModel(
            candidate,
            _removeSelectedOriginalLabel,
            string.Format(
                CultureInfo.CurrentCulture,
                _removeSelectedOriginalAccessibleNameFormat,
                summary),
            RemoveSelectedOriginal);
        _selectedBackupOriginalRows.Add(candidate.AssetId, row);
        SelectedBackupOriginals.Add(row);
    }

    private static string CreateCandidateSummary(
        UserDataBackupOriginalCandidate candidate) =>
        string.IsNullOrWhiteSpace(candidate.DisplayName)
        || string.Equals(
            candidate.DisplayName,
            candidate.ActualFilename,
            StringComparison.Ordinal)
            ? candidate.ActualFilename
            : $"{candidate.DisplayName} — {candidate.ActualFilename}";

    private async Task CreateBackupAsync()
    {
        if (!CanCreateBackup
            || SelectedBackupIntent is not BackupIntentOption intent)
        {
            return;
        }

        IReadOnlyList<Guid>? selectedAssetIds =
            intent.Value == UserDataBackupIntent.SelectedOriginals
                ? _selectedBackupOriginals.Keys.ToArray()
                : null;
        var request = new UserDataProtectionBackupRequest(
            BackupDestinationParentDirectory.Trim(),
            BackupDirectoryName.Trim(),
            intent.Value,
            selectedAssetIds);
        var cancellation = new CancellationTokenSource();
        lock (_backupCreationSync)
        {
            if (_backupCreationCancellation is not null)
            {
                cancellation.Dispose();
                return;
            }

            _backupCreationCancellation = cancellation;
        }

        SetCreatedBackupResult(null);
        NotifyBackupCreationStateChanged();
        IsBusy = true;
        SetBackupStatus(
            _strings.Get(UiTextKey.DataProtectionBackupInProgress));
        bool backendStarted = false;
        CancellationToken leaseToken = default;
        CancellationToken operationToken = cancellation.Token;
        CancellationTokenSource? operationCancellation = null;
        try
        {
            await using IMediaOperationLease lease =
                _uiWrites.Begin(cancellation.Token);
            leaseToken = lease.CancellationToken;
            operationCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellation.Token,
                    leaseToken);
            operationToken = operationCancellation.Token;
            await _metadataEditors.FlushAllAsync(operationToken);
            operationToken.ThrowIfCancellationRequested();
            backendStarted = true;
            UserDataBackupCreationResult result =
                await _backend.CreateBackupAsync(
                    request,
                    operationToken);
            SetBackupCreatedStatus(
                result,
                operationToken.IsCancellationRequested);
        }
        catch (OperationCanceledException exception)
        {
            SetBackupCancellationStatus(
                exception,
                backendStarted,
                cancellation.IsCancellationRequested,
                leaseToken.IsCancellationRequested);
        }
        catch (UserDataProtectionBackupException exception)
        {
            if (exception.Failure.CreatedBackup is
                UserDataBackupCreationResult created)
            {
                SetBackupCreatedStatus(
                    created,
                    cancellation.IsCancellationRequested);
                AppendBackupFailureStatus(exception.Failure);
            }
            else
            {
                var lines = new List<string>
                {
                    FailureText(
                        UiTextKey.DataProtectionBackupFailedFormat,
                        exception.Failure.Code)
                };
                AppendBackupCleanupFailure(
                    lines,
                    exception.Failure.CleanupFailure,
                    exception.Failure.Phase,
                    exception.Failure.Code);
                BackupStatusMessage =
                    string.Join(Environment.NewLine, lines);
            }
        }
        catch (Exception exception)
        {
            SetBackupStatus(FailureText(
                UiTextKey.DataProtectionBackupFailedFormat,
                ErrorCode(exception, "backup.failed")));
        }
        finally
        {
            bool cleared;
            lock (_backupCreationSync)
            {
                cleared = ReferenceEquals(
                    _backupCreationCancellation,
                    cancellation);
                if (cleared)
                {
                    _backupCreationCancellation = null;
                }
            }

            if (cleared)
            {
                NotifyBackupCreationStateChanged();
            }

            operationCancellation?.Dispose();
            cancellation.Dispose();
            IsBusy = false;
        }
    }

    private void RequestBackupCancellation()
    {
        CancellationTokenSource? cancellation;
        lock (_backupCreationSync)
        {
            cancellation = _backupCreationCancellation;
            if (cancellation is null
                || cancellation.IsCancellationRequested)
            {
                return;
            }
        }

        SetBackupStatus(
            _strings.Get(UiTextKey.DataProtectionBackupCancelling));
        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        OnPropertyChanged(nameof(CanCancelBackup));
        CancelBackupCommand.NotifyCanExecuteChanged();
    }

    private void NotifyBackupCreationStateChanged()
    {
        OnPropertyChanged(nameof(IsBackupCreating));
        OnPropertyChanged(nameof(CanCancelBackup));
        OnPropertyChanged(nameof(CanInspectCreatedBackup));
        OnPropertyChanged(nameof(CanOpenCreatedBackupFolder));
        CancelBackupCommand.NotifyCanExecuteChanged();
        InspectCreatedBackupCommand.NotifyCanExecuteChanged();
        OpenCreatedBackupFolderCommand.NotifyCanExecuteChanged();
    }

    private void SetBackupCreatedStatus(
        UserDataBackupCreationResult result,
        bool cancellationWasRequested)
    {
        SetCreatedBackupResult(result);
        string created = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.DataProtectionBackupCreatedFormat),
            result.BackupDirectory,
            result.ManifestPath);
        string completeness = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.DataProtectionBackupCompletenessFormat),
            result.Manifest.Completeness,
            result.Manifest.OriginalIssues?.Length ?? 0);
        BackupStatusMessage = cancellationWasRequested
            ? string.Join(
                Environment.NewLine,
                created,
                completeness,
                _strings.Get(
                    UiTextKey.DataProtectionBackupPublishedBeforeCancel))
            : string.Join(
                Environment.NewLine,
                created,
                completeness);
    }

    private void SetCreatedBackupResult(
        UserDataBackupCreationResult? result)
    {
        CancellationTokenSource? cancellation;
        lock (_createdBackupFolderOpenSync)
        {
            _createdBackupResult = result;
            _createdBackupFolderOpenTargetGeneration =
                checked(_createdBackupFolderOpenTargetGeneration + 1);
            _createdBackupFolderOpenTarget =
                result is null
                    ? null
                    : new CreatedBackupFolderOpenTarget(
                        result,
                        _hostIdentity,
                        _createdBackupFolderOpenTargetGeneration);
            _createdBackupFolderOpenOperationGeneration =
                checked(_createdBackupFolderOpenOperationGeneration + 1);
            cancellation = _createdBackupFolderOpenCancellation;
        }

        if (cancellation is not null)
        {
            try
            {
                cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (AggregateException)
            {
            }
        }

        OpenCreatedBackupFolderStatusMessage = string.Empty;
        OnPropertyChanged(nameof(CanInspectCreatedBackup));
        OnPropertyChanged(nameof(InspectCreatedBackupVisibility));
        OnPropertyChanged(nameof(InspectCreatedBackupHelpText));
        OnPropertyChanged(nameof(CanOpenCreatedBackupFolder));
        OnPropertyChanged(nameof(OpenCreatedBackupFolderVisibility));
        OnPropertyChanged(nameof(OpenCreatedBackupFolderHelpText));
        InspectCreatedBackupCommand.NotifyCanExecuteChanged();
        OpenCreatedBackupFolderCommand.NotifyCanExecuteChanged();
    }

    private void SetBackupCancellationStatus(
        OperationCanceledException exception,
        bool backendStarted,
        bool callerCancellationRequested,
        bool leaseCancellationRequested)
    {
        if (!UserDataProtectionBackupCancellation.TryGetFailure(
                exception,
                out UserDataProtectionBackupFailure? failure)
            || failure is null)
        {
            SetBackupStatus(_strings.Get(
                leaseCancellationRequested
                    ? UiTextKey.DataProtectionBackupCancelledByHost
                    : backendStarted
                        ? UiTextKey
                            .DataProtectionBackupCancelNoCompletedResult
                        : UiTextKey
                            .DataProtectionBackupCancelledBeforeStart));
            return;
        }

        if (failure.CreatedBackup is UserDataBackupCreationResult created)
        {
            SetBackupCreatedStatus(
                created,
                callerCancellationRequested
                || leaseCancellationRequested);
            AppendBackupFailureStatus(failure);
            return;
        }

        var lines = new List<string>();
        if (failure.WriteFailure is { FinalPublished: true })
        {
            lines.Add(_strings.Get(
                UiTextKey
                    .DataProtectionBackupCancelPublicationUnknown));
        }
        else if (failure.WriteFailure is { FinalPublished: false })
        {
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey
                        .DataProtectionBackupCancelledBeforePublishFormat),
                failure.Phase));
        }
        else if (failure.OperationId is null)
        {
            lines.Add(_strings.Get(
                UiTextKey.DataProtectionBackupCancelledBeforeStart));
        }
        else
        {
            lines.Add(_strings.Get(
                UiTextKey.DataProtectionBackupCancelNoCompletedResult));
        }

        AppendBackupCleanupFailure(
            lines,
            failure.CleanupFailure,
            failure.Phase,
            failure.Code);
        BackupStatusMessage = string.Join(Environment.NewLine, lines);
    }

    private void AppendBackupFailureStatus(
        UserDataProtectionBackupFailure failure)
    {
        var lines = new List<string> { BackupStatusMessage };
        AppendBackupCleanupFailure(
            lines,
            failure.CleanupFailure,
            failure.Phase,
            failure.Code);
        BackupStatusMessage = string.Join(Environment.NewLine, lines);
    }

    private void AppendBackupCleanupFailure(
        List<string> lines,
        UserDataProtectionBackupCleanupFailure? cleanup,
        string phase,
        string code)
    {
        if (cleanup is null
            && code != UserDataProtectionBackupErrorCode
                .OperationReleaseFailed)
        {
            return;
        }

        lines.Add(string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.DataProtectionBackupCleanupFailureFormat),
            cleanup?.Phase ?? phase,
            cleanup?.Code ?? code));
    }

    private TaskCompletionSource TrackRestoreRequest()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _restoreRequest, completion.Task);
        return completion;
    }

    private void EndRestoreRequest(TaskCompletionSource completion)
    {
        try
        {
            IsBusy = false;
            RaiseAvailabilityChanged();
        }
        finally
        {
            completion.TrySetResult();
        }
    }

    private async Task PrepareRestoreAsync()
    {
        if (!CanPrepareRestore
            || SelectedCreationMode is not RestoreCreationModeOption mode)
        {
            return;
        }

        LatestRestoreFailure = null;
        InvalidateRestoreReview();
        var request = new UserDataProtectionRestorePreviewRequest(
            BackupManifestPath.Trim(),
            RestoreTargetParentDirectory.Trim(),
            RestoreTargetDirectoryName.Trim(),
            RestoreNewSpaceDisplayName.Trim(),
            mode.Value);
        int inputRevision = _restoreInputRevision;
        var completion = TrackRestoreRequest();
        try
        {
            IsBusy = true;
            RestoreStatusMessage = _strings.Get(UiTextKey.DataProtectionPreparingRestore);
            RestoreAppliedVisibility = Visibility.Collapsed;
            await using IMediaOperationLease lease =
                _uiWrites.Begin(CancellationToken.None);
            lease.CancellationToken.ThrowIfCancellationRequested();
            UserDataProtectionRestoreReview review =
                await _backend.PrepareRestoreAsync(request, lease.CancellationToken);
            if (lease.CancellationToken.IsCancellationRequested
                || _restoreInputRevision != inputRevision
                || !RestoreRequestMatches(request))
            {
                bool released = await QueueRestoreReviewCancellation(review);
                if (released && _restoreReview is null && LatestRestoreFailure is null)
                {
                    RestoreStatusMessage = lease.CancellationToken.IsCancellationRequested
                        ? _strings.Get(UiTextKey.DataSpacesOperationCancelled)
                        : string.Format(
                            CultureInfo.CurrentCulture,
                            _strings.Get(UiTextKey.DataProtectionReviewStaleAfterPrepareFormat),
                            review.Preview.StagingDirectory);
                }

                return;
            }

            SetRestoreReview(review);
        }
        catch (UserDataProtectionRestoreException exception)
        {
            SetRestoreFailure(exception.Failure);
        }
        catch (OperationCanceledException exception)
        {
            if (UserDataProtectionRestoreCancellation.TryGetFailure(
                    exception,
                    out UserDataProtectionRestoreFailure? failure)
                && failure is not null)
            {
                SetRestoreFailure(failure);
            }
            else
            {
                RestoreStatusMessage =
                    _strings.Get(UiTextKey.DataSpacesOperationCancelled);
            }
        }
        catch (Exception exception)
        {
            RestoreStatusMessage = FailureText(
                UiTextKey.DataProtectionRestoreFailedFormat,
                ErrorCode(exception, "restore.prepare_failed"));
        }
        finally
        {
            EndRestoreRequest(completion);
        }
    }

    private async Task CancelRestoreReviewAsync()
    {
        if (!CanCancelRestoreReview
            || _restoreReview is not UserDataProtectionRestoreReview review)
        {
            return;
        }

        IsBusy = true;
        try
        {
            // Revoke confirmation before waiting for the exact ticket to close.
            if (!ClearRestoreReviewIf(review))
            {
                return;
            }

            int revision = ++_restoreInputRevision;
            string pending = _strings.Get(
                UiTextKey.DataProtectionCancellingRestoreReview);
            RestoreStatusMessage = pending;
            bool released = await QueueRestoreReviewCancellation(review);
            if (released && _restoreReview is null && RestoreStatusMessage == pending)
            {
                RestoreStatusMessage = revision == _restoreInputRevision
                    ? _strings.Get(UiTextKey.DataProtectionRestoreReviewCancelled)
                    : string.Empty;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ApplyRestoreAsync()
    {
        if (!CanApplyRestore
            || _restoreReview is not UserDataProtectionRestoreReview review)
        {
            return;
        }

        int inputRevision = _restoreInputRevision;
        var completion = TrackRestoreRequest();
        bool submitted = false;
        try
        {
            IsBusy = true;
            ClearRestoreOpenTarget();
            // Take the exact ticket out of the form. Navigation can no longer cancel
            // it behind the service's back while a confirmed apply is in flight.
            if (!ClearRestoreReviewIf(review))
                return;

            RestoreStatusMessage = _strings.Get(UiTextKey.DataProtectionApplyingRestore);
            await using IMediaOperationLease lease = _uiWrites.Begin(CancellationToken.None);
            lease.CancellationToken.ThrowIfCancellationRequested();
            if (inputRevision != _restoreInputRevision)
            {
                RestoreStatusMessage = _strings.Get(UiTextKey.DataProtectionReviewInvalidated);
                return;
            }

            Task<UserDataProtectionRestoreResult> applying = _backend.ApplyRestoreAsync(
                review,
                review.CreateConfirmation(confirmRestore: true),
                CancellationToken.None);
            submitted = true;
            UserDataProtectionRestoreResult result = await applying;
            RestoreAppliedText = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.DataProtectionRestoreAppliedFormat),
                result.Applied.DataRoot,
                result.SpaceId.ToString(),
                result.Preview.Manifest.BackupId.ToString("D"),
                result.Applied.OriginalCompleteness,
                result.Applied.OriginalIssues.Length);
            RestoreAppliedVisibility = Visibility.Visible;
            RestoreStatusMessage = RestoreAppliedText;
            if (inputRevision != _restoreInputRevision)
            {
                RestoreStatusMessage += Environment.NewLine
                    + _strings.Get(
                        UiTextKey.DataProtectionReviewChangedDuringApply);
            }
            else
            {
                SetRestoreOpenTarget(result);
            }

            LatestRestoreFailure = null;
        }
        catch (UserDataProtectionRestoreException exception)
        {
            SetRestoreFailure(exception.Failure);
            ClearRestoreOpenTarget();
        }
        catch (OperationCanceledException exception)
        {
            if (UserDataProtectionRestoreCancellation.TryGetFailure(
                    exception,
                    out UserDataProtectionRestoreFailure? failure)
                && failure is not null)
            {
                SetRestoreFailure(failure);
            }
            else
            {
                RestoreStatusMessage =
                    _strings.Get(UiTextKey.DataSpacesOperationCancelled);
            }

            ClearRestoreOpenTarget();
        }
        catch (Exception exception)
        {
            RestoreStatusMessage = FailureText(
                UiTextKey.DataProtectionRestoreFailedFormat,
                ErrorCode(exception, "restore.apply_failed"));
            ClearRestoreOpenTarget();
        }
        finally
        {
            try
            {
                // Without an accepted apply, the UI still owns release of this review.
                if (!submitted)
                {
                    string failure = RestoreStatusMessage;
                    if (!await QueueRestoreReviewCancellation(review)
                        && !string.IsNullOrWhiteSpace(failure)
                        && !StringComparer.Ordinal.Equals(failure, RestoreStatusMessage))
                    {
                        RestoreStatusMessage = failure + Environment.NewLine + RestoreStatusMessage;
                    }
                }
            }
            finally
            {
                EndRestoreRequest(completion);
            }
        }
    }

    private async Task OpenRestoredSpaceAsync(
        CancellationToken cancellationToken)
    {
        RestoreOpenTarget? target = _restoreOpenTarget;
        if (target is null
            || !IsRestoreOpenTargetCurrent(target)
            || _isOpeningRestoredSpace)
        {
            return;
        }

        _isOpeningRestoredSpace = true;
        RestoreOpenStatusMessage = string.Empty;
        RaiseAvailabilityChanged();
        try
        {
            await using IMediaOperationLease lease =
                _uiWrites.Begin(cancellationToken);
            ManagedSpaceLaunchRequestResult result =
                await _managedSpaces.RequestOpenAsync(
                    target.SpaceId,
                    lease.CancellationToken);
            if (!IsRestoreOpenTargetCurrent(target))
            {
                return;
            }

            RestoreOpenStatusMessage = result.Requested
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey
                            .DataProtectionOpenRestoredSpaceRequestedFormat),
                    target.SpaceId)
                : FailureText(
                    UiTextKey.DataProtectionOpenRestoredSpaceFailedFormat,
                    result.ErrorCode
                        ?? _strings.Get(UiTextKey.DataSpacesUnknownValue));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (IsRestoreOpenTargetCurrent(target))
            {
                RestoreOpenStatusMessage = FailureText(
                    UiTextKey.DataProtectionOpenRestoredSpaceFailedFormat,
                    ErrorCode(exception, "space.open.request_failed"));
            }
        }
        finally
        {
            _isOpeningRestoredSpace = false;
            RaiseAvailabilityChanged();
        }
    }

    private void SetRestoreOpenTarget(UserDataProtectionRestoreResult result)
    {
        var target = new RestoreOpenTarget(
            result.SpaceId,
            result.Preview.Manifest.BackupId,
            _hostIdentity,
            checked(++_restoreOpenTargetGeneration));
        _restoreOpenTarget = target;
        RestoreOpenVisibility = Visibility.Visible;
        RestoreOpenStatusMessage = string.Empty;
        RaiseAvailabilityChanged();
    }

    private void ClearRestoreOpenTarget()
    {
        _restoreOpenTargetGeneration = checked(_restoreOpenTargetGeneration + 1);
        _restoreOpenTarget = null;
        RestoreOpenVisibility = Visibility.Collapsed;
        RestoreOpenStatusMessage = string.Empty;
        RaiseAvailabilityChanged();
    }

    private bool IsRestoreOpenTargetCurrent(RestoreOpenTarget target) =>
        ReferenceEquals(_restoreOpenTarget, target)
        && ReferenceEquals(target.HostIdentity, _hostIdentity)
        && target.Generation == _restoreOpenTargetGeneration;

    private void BackupSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedOriginalCount));
        OnPropertyChanged(nameof(SelectedOriginalCountText));
        OnPropertyChanged(nameof(CanCreateBackup));
        RaiseBackupRequestPreviewChanged();
    }

    private long ReviewOriginalCount =>
        (_reviewOmittedOnly ? 0L : _reviewMembers.Length) + _reviewIssues.Length;

    private bool CanMoveReviewOriginals(int direction) =>
        _restoreReview is not null && !IsBusy && (direction < 0
            ? _reviewOriginalsPage > 0
            : ((long)_reviewOriginalsPage + 1) * InspectionOriginalsPageSize
                < ReviewOriginalCount);

    private void MoveReviewOriginals(int direction)
    {
        if (!CanMoveReviewOriginals(direction))
            return;

        _reviewOriginalsPage += direction;
        RenderReviewOriginals();
    }

    private void SetReviewOriginals(UserDataBackupManifest? manifest)
    {
        // The standalone inspection may refer to another snapshot of the same path.
        _reviewMembers = manifest is null ? [] : OrderedOriginalMembers(manifest);
        _reviewIssues = manifest is null ? [] : OrderedOriginalIssues(manifest);
        _reviewOriginalsPage = 0;
        _reviewOmittedOnly = _reviewIssues.Length != 0;
        OnPropertyChanged(nameof(ReviewOmittedOnly));
        ReviewOriginalsSummary = manifest is null
            ? string.Empty
            : string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.DataProtectionReviewOriginalsSummaryFormat),
                InspectionSourceText(manifest),
                InspectionCompletenessLabel(manifest.Completeness),
                _reviewMembers.Length,
                _reviewIssues.Length);
        RenderReviewOriginals();
    }

    private void RenderReviewOriginals()
    {
        long total = ReviewOriginalCount;
        long start = (long)_reviewOriginalsPage * InspectionOriginalsPageSize;
        long end = Math.Min(start + InspectionOriginalsPageSize, total);
        ReviewOriginals = [.. ProjectOriginalPage(
            _reviewMembers, _reviewIssues, _reviewOmittedOnly, start, end)];
        ReviewOriginalsPageText = _restoreReview is null
            ? string.Empty
            : total == 0
                ? _reviewOmittedOnly
                    ? _inspectionOriginalsOmittedEmptyMessage
                    : _inspectionOriginalsEmptyMessage
                : string.Format(
                    CultureInfo.CurrentCulture,
                    _reviewOmittedOnly
                        ? _inspectionOriginalsOmittedPageFormat
                        : _inspectionOriginalsPageFormat,
                    start + 1, end, total);
        ReviewPreviousOriginalsCommand.NotifyCanExecuteChanged();
        ReviewNextOriginalsCommand.NotifyCanExecuteChanged();
    }

    private void SetRestoreReview(UserDataProtectionRestoreReview review)
    {
        if (_restoreReview is UserDataProtectionRestoreReview previous
            && !ReferenceEquals(previous, review))
        {
            ClearRestoreReviewIf(previous);
            _ = QueueRestoreReviewCancellation(previous);
        }

        _restoreReview = review;
        RestoreConfirmed = false;
        RestoreReviewSummary = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.DataProtectionReviewSummaryFormat),
            review.Inspection.Manifest.BackupId.ToString("D"),
            review.Inspection.ManifestPath,
            review.Inspection.ManifestSha256,
            review.Source.SourceSpaceState,
            review.Inspection.Manifest.Completeness,
            review.Stage.SanitizationState,
            review.ReconfirmationCount,
            review.OriginalIssueCount);
        RestoreReviewTarget = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.DataProtectionReviewTargetFormat),
            review.Target.NewSpaceDisplayName,
            review.Target.ParentDirectory,
            review.Target.DirectoryName,
            review.Target.CreationMode);
        SetReviewOriginals(review.Preview.Manifest);
        // Each original issue is represented by its root, path and code in the
        // paged list. Never echo free-form issue details from the manifest.
        RestoreWarningsText = string.Join(
            Environment.NewLine,
            review.Warnings
                .Where(warning => !warning.Code.StartsWith(
                    "restore.original_issue.", StringComparison.Ordinal))
                .Select(warning =>
                    $"{warning.Severity}: {warning.Code}: {warning.Message}"));
        RestoreWarningsVisibility = RestoreWarningsText.Length == 0
            ? Visibility.Collapsed
            : Visibility.Visible;
        RestoreReviewVisibility = Visibility.Visible;
        RestoreStatusMessage =
            _strings.Get(UiTextKey.DataProtectionReviewReady);
        RaiseAvailabilityChanged();
    }

    private void InvalidateRestoreReview()
    {
        _restoreInputRevision++;
        ClearRestoreOpenTarget();
        if (_restoreReview is not UserDataProtectionRestoreReview review)
        {
            ClearRestoreReviewCore();
            return;
        }

        bool cleared = ClearRestoreReviewIf(review);
        if (cleared)
        {
            RestoreStatusMessage =
                _strings.Get(UiTextKey.DataProtectionReviewInvalidated);
        }

        _ = QueueRestoreReviewCancellation(review);
    }

    private void ClearRestoreReviewCore()
    {
        _restoreReview = null;
        RestoreConfirmed = false;
        RestoreReviewVisibility = Visibility.Collapsed;
        RestoreWarningsVisibility = Visibility.Collapsed;
        RestoreReviewSummary = string.Empty;
        RestoreReviewTarget = string.Empty;
        RestoreWarningsText = string.Empty;
        SetReviewOriginals(null);
        RaiseAvailabilityChanged();
    }

    private bool ClearRestoreReviewIf(UserDataProtectionRestoreReview review)
    {
        if (!ReferenceEquals(_restoreReview, review))
        {
            return false;
        }

        ClearRestoreReviewCore();
        return true;
    }

    private Task<bool> QueueRestoreReviewCancellation(
        UserDataProtectionRestoreReview review)
    {
        lock (_restoreCancellationSync)
        {
            if (_restoreCancellationTasks.TryGetValue(review, out Task<bool>? task))
            {
                return task;
            }

            task = CancelRestoreReviewExactAsync(review);
            _restoreCancellationTasks.Add(review, task);
            return task;
        }
    }

    private async Task<bool> CancelRestoreReviewExactAsync(
        UserDataProtectionRestoreReview review)
    {
        try
        {
            UserDataProtectionRestoreCleanupFailure? cleanup =
                await _backend.CancelRestoreAsync(
                    review,
                    CancellationToken.None);
            ClearRestoreReviewIf(review);
            if (cleanup is null)
            {
                return true;
            }

            SetRestoreFailure(CreateCleanupFailure(review, cleanup));
        }
        catch (UserDataProtectionRestoreException exception)
        {
            ClearRestoreReviewIf(review);
            SetRestoreFailure(exception.Failure);
        }
        catch (Exception exception)
        {
            ClearRestoreReviewIf(review);
            SetRestoreFailure(new UserDataProtectionRestoreFailure(
                "restore.cancel_failed",
                "cancel",
                exception.Message,
                review.Inspection.Manifest.BackupId,
                review.Preview.StagingDirectory,
                RegistrationState: null,
                SpaceId: null,
                KnownOwnedPaths: [review.Preview.StagingDirectory],
                Preview: review.Preview,
                Review: review));
        }

        return false;
    }

    private static UserDataProtectionRestoreFailure CreateCleanupFailure(
        UserDataProtectionRestoreReview review,
        UserDataProtectionRestoreCleanupFailure cleanup) =>
        new(
            cleanup.Code,
            cleanup.Phase,
            cleanup.Message,
            review.Inspection.Manifest.BackupId,
            review.Preview.StagingDirectory,
            RegistrationState: null,
            SpaceId: null,
            KnownOwnedPaths: [review.Preview.StagingDirectory],
            Preview: review.Preview,
            Review: review,
            CleanupFailure: cleanup);

    public Task CancelInspectionForNavigationAsync() =>
        Task.WhenAll(InvalidatePathPicker(), BeginInvalidateBackupInspection(showInputChanged: false));

    public async Task DeactivateAsync()
    {
        Interlocked.Exchange(ref _inspectionViewActive, 0);
        Task pathPicker = InvalidatePathPicker();
        NotifyPathAvailability();
        OnPropertyChanged(nameof(CanInspectBackup));
        OnPropertyChanged(nameof(CanInspectCreatedBackup));
        OnPropertyChanged(nameof(CanOpenCreatedBackupFolder));
        InspectBackupCommand.NotifyCanExecuteChanged();
        InspectCreatedBackupCommand.NotifyCanExecuteChanged();
        OpenCreatedBackupFolderCommand.NotifyCanExecuteChanged();
        Task restoreRequest = Volatile.Read(ref _restoreRequest);
        Task candidateLoad =
            _backupCandidateLoadTask ?? Task.CompletedTask;
        CancelBackupCandidateWork();
        Interlocked.Increment(ref _backupCandidateGeneration);
        _backupCandidatesQuery = null;
        _backupCandidatesQueryCurrent = false;
        _backupCandidatesNextOffset = null;
        BackupOriginalCandidates.Clear();
        BackupCandidatesPageText = string.Empty;
        BackupCandidatesEmptyVisibility = Visibility.Collapsed;
        LoadMoreBackupCandidatesVisibility = Visibility.Collapsed;
        Task createdBackupFolderOpen =
            InvalidateCreatedBackupFolderOpenRequest(
                clearStatus: true);
        Task inspection = BeginInvalidateBackupInspection(
            showInputChanged: false);
        InvalidateRestoreReview();
        Task[] cleanup;
        lock (_restoreCancellationSync)
            cleanup = [.. _restoreCancellationTasks.Values];
        await Task.WhenAll(candidateLoad, restoreRequest, pathPicker);
        await DeactivateCoreAsync(
            inspection,
            cleanup,
            createdBackupFolderOpen);
    }

    private static async Task DeactivateCoreAsync(
        Task inspection,
        IReadOnlyList<Task> cleanup,
        Task createdBackupFolderOpen)
    {
        await inspection;
        await Task.WhenAll(cleanup);
        await createdBackupFolderOpen;
    }

    public async Task WaitForRestoreCleanupAsync()
    {
        await Volatile.Read(ref _restoreRequest);
        while (true)
        {
            Task[] pending;
            lock (_restoreCancellationSync)
            {
                pending = [.. _restoreCancellationTasks.Values];
            }

            if (pending.All(task => task.IsCompleted))
            {
                return;
            }

            await Task.WhenAll(pending);
        }
    }

    private sealed class RestoreReviewReferenceComparer
        : IEqualityComparer<UserDataProtectionRestoreReview>
    {
        public static readonly RestoreReviewReferenceComparer Instance = new();

        public bool Equals(
            UserDataProtectionRestoreReview? x,
            UserDataProtectionRestoreReview? y) =>
            ReferenceEquals(x, y);

        public int GetHashCode(UserDataProtectionRestoreReview obj) =>
            RuntimeHelpers.GetHashCode(obj);
    }

    private void SetRestoreFailure(UserDataProtectionRestoreFailure failure)
    {
        LatestRestoreFailure =
            new DataProtectionRestoreFailureSnapshot(failure);
        var lines = new List<string>
        {
            FailureText(
                UiTextKey.DataProtectionRestoreFailedFormat,
                failure.Code),
            string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.DataProtectionRestoreFailureFactsFormat),
                failure.Phase,
                failure.BackupId?.ToString("D")
                    ?? _strings.Get(UiTextKey.DataSpacesUnknownValue),
                failure.RegistrationState
                    ?? _strings.Get(UiTextKey.DataSpacesUnknownValue),
                failure.SpaceId?.ToString()
                    ?? _strings.Get(UiTextKey.DataSpacesUnknownValue),
                failure.StagingDirectory
                    ?? _strings.Get(UiTextKey.DataSpacesUnknownValue))
        };
        if (failure.Applied is UserDataRestoreAppliedNewSpace applied)
        {
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.DataSpacesAppliedIdentityFormat),
                applied.SpaceId.ToString(),
                applied.DataRoot));
        }

        lines.Add(string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.DataSpacesKnownOwnedPathsCountFormat),
            failure.KnownOwnedPaths.Count));
        if (failure.CleanupFailure is UserDataProtectionRestoreCleanupFailure cleanup)
        {
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.DataProtectionRestoreCleanupFailureFormat),
                cleanup.Phase,
                cleanup.Code,
                cleanup.Message));
        }

        RestoreStatusMessage = string.Join(Environment.NewLine, lines);
        RestoreAppliedVisibility =
            failure.Applied is null
                ? Visibility.Collapsed
                : Visibility.Visible;
        RestoreAppliedText =
            failure.Applied is UserDataRestoreAppliedNewSpace failedApplied
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.DataProtectionRestoreAppliedFormat),
                    failedApplied.DataRoot,
                    failedApplied.SpaceId.ToString(),
                    failure.BackupId?.ToString("D")
                        ?? _strings.Get(UiTextKey.DataSpacesUnknownValue),
                    failedApplied.OriginalCompleteness,
                    failedApplied.OriginalIssues.Length)
                : string.Empty;
    }

    private void SetBackupStatus(string message) =>
        BackupStatusMessage = message;

    private bool RestoreRequestMatches(
        UserDataProtectionRestorePreviewRequest request) =>
        StringComparer.Ordinal.Equals(
            BackupManifestPath.Trim(),
            request.BackupManifestPath)
        && StringComparer.OrdinalIgnoreCase.Equals(
            RestoreTargetParentDirectory.Trim(),
            request.TargetParentDirectory)
        && StringComparer.Ordinal.Equals(
            RestoreTargetDirectoryName.Trim(),
            request.TargetDirectoryName)
        && StringComparer.Ordinal.Equals(
            RestoreNewSpaceDisplayName.Trim(),
            request.NewSpaceDisplayName)
        && SelectedCreationMode?.Value == request.CreationMode;

    private void RaiseAvailabilityChanged()
    {
        OnPropertyChanged(nameof(CanCreateBackup));
        OnPropertyChanged(nameof(CanInspectBackup));
        OnPropertyChanged(nameof(CanInspectCreatedBackup));
        OnPropertyChanged(nameof(CanOpenCreatedBackupFolder));
        OnPropertyChanged(nameof(CanRefreshBackupCandidates));
        OnPropertyChanged(nameof(CanLoadMoreBackupCandidates));
        OnPropertyChanged(nameof(CanPrepareRestore));
        OnPropertyChanged(nameof(CanCancelRestoreReview));
        CancelRestoreReviewCommand?.NotifyCanExecuteChanged();
        ReviewPreviousOriginalsCommand?.NotifyCanExecuteChanged();
        ReviewNextOriginalsCommand?.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanApplyRestore));
        OnPropertyChanged(nameof(CanOpenRestoredSpace));
        InspectBackupCommand.NotifyCanExecuteChanged();
        InspectCreatedBackupCommand.NotifyCanExecuteChanged();
        OpenCreatedBackupFolderCommand.NotifyCanExecuteChanged();
        OpenRestoredSpaceCommand?.NotifyCanExecuteChanged();
    }

    private void RaiseBackupRequestPreviewChanged()
    {
        OnPropertyChanged(nameof(BackupRequestOriginalCount));
        OnPropertyChanged(nameof(BackupRequestOriginalCountText));
        OnPropertyChanged(nameof(BackupRequestScopeText));
    }

    private string FailureText(string formatKey, params object[] arguments) =>
        string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(formatKey),
            arguments);

    private static bool IsAbsolute(string path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path);

    private static string ErrorCode(Exception exception, string fallback) =>
        exception switch
        {
            UserDataProtectionRestoreException restore => restore.Failure.Code,
            UserDataProtectionBackupException backupOperation =>
                backupOperation.Failure.Code,
            UserDataBackupException backup => backup.Code,
            MetadataFlushFailedException metadata => metadata.ErrorCode,
            AggregateException aggregate
                when MetadataFlushErrorCode(aggregate) is string metadataCode =>
                metadataCode,
            MediaOperationRejectedException => "desktop.ui_writes_stopped",
            _ => fallback
        };

    private static string? MetadataFlushErrorCode(
        AggregateException exception) =>
        exception
            .Flatten()
            .InnerExceptions
            .OfType<MetadataFlushFailedException>()
            .Select(error => error.ErrorCode)
            .FirstOrDefault();
}
