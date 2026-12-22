using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Infrastructure.Settings;
using TraceFold.Media.Infrastructure.Spaces;

namespace TraceFold.Media.Desktop.Pages;

public sealed record DataSpaceNamespaceIntentOption(
    string Label,
    ManagedSpaceNamespaceIntent Value);

public sealed partial class DataSpaceCatalogItemViewModel : ObservableObject
{
    public DataSpaceCatalogItemViewModel(
        SpaceCatalogEntry entry,
        IUiStringProvider strings,
        Func<DataSpaceCatalogItemViewModel, Task> open,
        Func<DataSpaceCatalogItemViewModel, bool> canOpen,
        Func<DataSpaceCatalogItemViewModel, Task> checkOfflineRoot,
        Func<DataSpaceCatalogItemViewModel, Task> rename,
        Func<DataSpaceCatalogItemViewModel, Task> recoverRename,
        SpaceId? currentManagedSpaceId,
        int catalogVersion)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(strings);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(canOpen);
        ArgumentNullException.ThrowIfNull(checkOfflineRoot);
        ArgumentNullException.ThrowIfNull(rename);
        ArgumentNullException.ThrowIfNull(recoverRename);

        SpaceId = entry.SpaceId;
        DisplayName = entry.VerifiedDisplayName
            ?? entry.PendingRename?.NewDisplayName
            ?? strings.Get(UiTextKey.DataSpacesUnverifiedName);
        RootPath = entry.ObservedCanonicalRoot ?? entry.RegisteredRoot;
        ReasonCode = entry.ReasonCode;
        StateText = EntryStateText(entry.State, strings);
        State = entry.State;
        PendingRename = entry.PendingRename;
        OpenLabel = strings.Get(UiTextKey.DataSpacesOpen);
        OpenCommand = new AsyncRelayCommand(
            () => open(this),
            () => CanOpen && canOpen(this));
        CheckOfflineRootLabel =
            strings.Get(UiTextKey.DataSpacesCheckOfflineRoot);
        CheckOfflineRootAutomationName = string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(
                UiTextKey.DataSpacesCheckOfflineRootAutomationNameFormat),
            DisplayName);
        CheckOfflineRootAutomationId =
            "CheckOfflineRoot_" + entry.SpaceId;
        CheckOfflineRootCommand = new AsyncRelayCommand(
            () => checkOfflineRoot(this));
        PendingRenameText = entry.PendingRename is
            PendingManagedSpaceRename pending
            ? string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(
                    UiTextKey.DataSpacesPendingRenameFormat),
                pending.OldDisplayName,
                pending.NewDisplayName,
                pending.InitiatingSpaceId,
                pending.OperationId,
                pending.StateCode)
            : string.Empty;
        PendingRenameVisibility =
            entry.PendingRename is null
                ? Visibility.Collapsed
                : Visibility.Visible;
        RenameLabel = strings.Get(UiTextKey.DataSpacesRename);
        RenameAutomationName = string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(
                UiTextKey.DataSpacesRenameAutomationNameFormat),
            DisplayName);
        RenameAutomationId =
            "RenameManagedSpace_" + entry.SpaceId;
        RecoverRenameLabel = strings.Get(
            UiTextKey.DataSpacesRecoverRename);
        RecoverRenameAutomationName = string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(
                UiTextKey.DataSpacesRecoverRenameAutomationNameFormat),
            DisplayName);
        RecoverRenameAutomationId =
            "RecoverManagedSpaceRename_" + entry.SpaceId;
        CanRename =
            currentManagedSpaceId is SpaceId current
            && current != entry.SpaceId
            && entry.State == SpaceCatalogEntryState.Ready
            && entry.PendingRename is null;
        CanRecoverRename =
            currentManagedSpaceId is SpaceId recoveryHost
            && recoveryHost != entry.SpaceId
            && entry.PendingRename is
                PendingManagedSpaceRename pendingRename
            && pendingRename.InitiatingSpaceId
                == recoveryHost;
        RenameVisibility = CanRename
            ? Visibility.Visible
            : Visibility.Collapsed;
        RecoverRenameVisibility = CanRecoverRename
            ? Visibility.Visible
            : Visibility.Collapsed;
        RenameCommand = new AsyncRelayCommand(
            () => rename(this));
        RecoverRenameCommand = new AsyncRelayCommand(
            () => recoverRename(this));
        CatalogVersion = catalogVersion;
        AutomationId = "DataSpaceEntry_" + entry.SpaceId;
        AccessibleName = string.Format(
            CultureInfo.CurrentCulture,
            strings.Get(UiTextKey.DataSpacesEntryAccessibleNameFormat),
            DisplayName,
            StateText,
            RootPath);
    }

    public SpaceId SpaceId { get; }

    public string DisplayName { get; }

    public string StateText { get; }

    public SpaceCatalogEntryState State { get; }

    public string RootPath { get; }

    public string ReasonCode { get; }

    public string OpenLabel { get; }

    public string AutomationId { get; }

    public string AccessibleName { get; }

    public IAsyncRelayCommand OpenCommand { get; }

    public string CheckOfflineRootLabel { get; }

    public string CheckOfflineRootAutomationName { get; }

    public string CheckOfflineRootAutomationId { get; }

    public IAsyncRelayCommand CheckOfflineRootCommand { get; }

    public string RenameLabel { get; }

    public string RenameAutomationName { get; }

    public string RenameAutomationId { get; }

    public IAsyncRelayCommand RenameCommand { get; }

    public string RecoverRenameLabel { get; }

    public string RecoverRenameAutomationName { get; }

    public string RecoverRenameAutomationId { get; }

    public IAsyncRelayCommand RecoverRenameCommand { get; }

    public PendingManagedSpaceRename? PendingRename { get; }

    public string PendingRenameText { get; }

    public Visibility PendingRenameVisibility { get; }

    public Visibility RenameVisibility { get; }

    public Visibility RecoverRenameVisibility { get; }

    public bool CanRename { get; }

    public bool CanRecoverRename { get; }

    public int CatalogVersion { get; }

    public bool CanOpen =>
        State == SpaceCatalogEntryState.Ready
        && PendingRename is null;

    private string _offlineCheckText = string.Empty;
    private string _offlineCheckReasonCode = string.Empty;
    private Visibility _offlineCheckVisibility = Visibility.Collapsed;

    public string OfflineCheckText
    {
        get => _offlineCheckText;
        private set => SetProperty(ref _offlineCheckText, value);
    }

    public string OfflineCheckReasonCode
    {
        get => _offlineCheckReasonCode;
        private set => SetProperty(
            ref _offlineCheckReasonCode,
            value);
    }

    public Visibility OfflineCheckVisibility
    {
        get => _offlineCheckVisibility;
        private set => SetProperty(
            ref _offlineCheckVisibility,
            value);
    }

    public OfflineSpaceRootCheckState? OfflineCheckState { get; private set; }

    public void SetOfflineCheck(
        string text,
        string reasonCode,
        OfflineSpaceRootCheckState? state)
    {
        OfflineCheckText = text;
        OfflineCheckReasonCode = reasonCode;
        OfflineCheckState = state;
        OfflineCheckVisibility = string.IsNullOrWhiteSpace(text)
            ? Visibility.Collapsed
            : Visibility.Visible;
        OnPropertyChanged(nameof(OfflineCheckState));
    }

    public void ClearOfflineCheck() =>
        SetOfflineCheck(
            string.Empty,
            string.Empty,
            state: null);

    private static string EntryStateText(
        SpaceCatalogEntryState state,
        IUiStringProvider strings) =>
        state switch
        {
            SpaceCatalogEntryState.Ready =>
                strings.Get(UiTextKey.DataSpacesEntryReady),
            SpaceCatalogEntryState.Unavailable =>
                strings.Get(UiTextKey.DataSpacesEntryUnavailable),
            _ => strings.Get(UiTextKey.DataSpacesEntryUnknown)
        };
}

public sealed partial class DataSpacesViewModel : ObservableObject
{
    private readonly IDataSpacesBackend _backend;
    private readonly IUiWriteGate _uiWrites;
    private readonly IFolderPicker _folderPicker;
    private readonly IUiStringProvider _strings;
    private readonly IManagedSpaceRenameDialogService
        _renameDialogs;
    private readonly string _chooseOfflineRootTitle;
    private readonly SpaceId? _currentManagedSpaceId;
    private SpaceCatalogSnapshot? _catalogSnapshot;
    private (SpaceId Id, string Name, bool Ready)? _createdSpace;
    private int _catalogVersion;
    private int _offlineCheckVersion;
    private DataSpaceCatalogItemViewModel? _activeOfflineCheckItem;
    private CancellationTokenSource? _pageLifetime;
    private bool _pageActive;
    private bool _activated;
    private bool _isBusy;
    private bool _createBootstrapConfirmed;
    private string _createDisplayName = string.Empty;
    private string _createParentDirectory = string.Empty;
    private int _createParentRevision;
    private string? _lastParentPickerError;
    private string _createDirectoryName = string.Empty;
    private DataSpaceNamespaceIntentOption? _selectedNamespaceIntent;
    private string _catalogStateText = string.Empty;
    private string _catalogReasonCode = string.Empty;
    private string _createBlockedText = string.Empty;
    private string _statusMessage = string.Empty;
    private string _createdSpaceSummary = string.Empty;
    private Visibility _createdSpaceSummaryVisibility = Visibility.Collapsed;
    private Visibility _bootstrapConfirmationVisibility = Visibility.Collapsed;
    private Visibility _catalogEmptyVisibility = Visibility.Collapsed;
    private Visibility _createBlockedVisibility = Visibility.Collapsed;

    public DataSpacesViewModel(
        IDataSpacesBackend backend,
        IUiWriteGate uiWrites,
        IFolderPicker folderPicker,
        AppDataPaths paths,
        DesktopSpaceIdentity currentSpace,
        IUiStringProvider strings,
        IManagedSpaceRenameDialogService renameDialogs)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _uiWrites = uiWrites
            ?? throw new ArgumentNullException(nameof(uiWrites));
        _folderPicker = folderPicker
            ?? throw new ArgumentNullException(nameof(folderPicker));
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(currentSpace);
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        _renameDialogs = renameDialogs
            ?? throw new ArgumentNullException(
                nameof(renameDialogs));
        _currentManagedSpaceId =
            currentSpace.ManagedContext?.SpaceId;

        TabTitle = strings.Get(UiTextKey.DataSpacesTabTitle);
        TabAutomationName =
            strings.Get(UiTextKey.DataSpacesTabAutomationName);
        Heading = strings.Get(UiTextKey.DataSpacesHeading);
        Description = strings.Get(UiTextKey.DataSpacesDescription);
        CurrentHeading = strings.Get(UiTextKey.DataSpacesCurrentHeading);
        NameLabel = strings.Get(UiTextKey.DataSpacesCurrentNameLabel);
        IdLabel = strings.Get(UiTextKey.DataSpacesCurrentIdLabel);
        RootLabel = strings.Get(UiTextKey.DataSpacesCurrentRootLabel);
        DatabaseLabel = strings.Get(UiTextKey.DataSpacesCurrentDatabaseLabel);
        LogsLabel = strings.Get(UiTextKey.DataSpacesCurrentLogsLabel);
        WorkLabel = strings.Get(UiTextKey.DataSpacesCurrentWorkLabel);
        RefreshCatalogLabel =
            strings.Get(UiTextKey.DataSpacesRefreshCatalog);
        CatalogHeading = strings.Get(UiTextKey.DataSpacesCatalogHeading);
        CatalogDescription =
            strings.Get(UiTextKey.DataSpacesCatalogDescription);
        CatalogEmptyMessage =
            strings.Get(UiTextKey.DataSpacesCatalogEmpty);
        CreateHeading = strings.Get(UiTextKey.DataSpacesCreateHeading);
        CreateDescription =
            strings.Get(UiTextKey.DataSpacesCreateDescription);
        DisplayNameLabel =
            strings.Get(UiTextKey.DataSpacesDisplayNameLabel);
        DisplayNamePlaceholder =
            strings.Get(UiTextKey.DataSpacesDisplayNamePlaceholder);
        ParentDirectoryLabel =
            strings.Get(UiTextKey.DataSpacesParentDirectoryLabel);
        ParentDirectoryPlaceholder =
            strings.Get(UiTextKey.DataSpacesParentDirectoryPlaceholder);
        DirectoryNameLabel =
            strings.Get(UiTextKey.DataSpacesDirectoryNameLabel);
        DirectoryNamePlaceholder =
            strings.Get(UiTextKey.DataSpacesDirectoryNamePlaceholder);
        NamespaceIntentLabel =
            strings.Get(UiTextKey.DataSpacesNamespaceIntentLabel);
        BootstrapWarning =
            strings.Get(UiTextKey.DataSpacesBootstrapWarning);
        BootstrapConfirmLabel =
            strings.Get(UiTextKey.DataSpacesBootstrapConfirmLabel);
        ChooseFolderLabel = strings.Get(UiTextKey.DataSpacesChooseFolder);
        _chooseOfflineRootTitle =
            strings.Get(UiTextKey.DataSpacesChooseOfflineRootTitle);
        CreateSpaceLabel = strings.Get(UiTextKey.DataSpacesCreateButton);
        OpenCreatedSpaceLabel =
            strings.Get(UiTextKey.DataSpacesOpenCreatedSpace);

        CurrentSpaceName = currentSpace.ManagedContext?.Descriptor.DisplayName
            ?? strings.Get(UiTextKey.DataSpacesLegacyName);
        CurrentSpaceId = currentSpace.ManagedContext?.SpaceId.ToString()
            ?? strings.Get(UiTextKey.DataSpacesUnassigned);
        RootDirectory = paths.RootDirectory;
        DatabasePath = paths.DatabasePath;
        LogsDirectory = paths.LogsDirectory;
        WorkDirectory = paths.DefaultWorkDirectory;

        NamespaceIntentOptions =
        [
            new(
                strings.Get(UiTextKey.DataSpacesIntentExisting),
                ManagedSpaceNamespaceIntent.ExistingNamespace),
            new(
                strings.Get(UiTextKey.DataSpacesIntentBootstrap),
                ManagedSpaceNamespaceIntent.BootstrapNewNamespace)
        ];

        RefreshCatalogCommand = new AsyncRelayCommand(RefreshCatalogAsync);
        ChooseCreateParentCommand =
            new AsyncRelayCommand(ChooseCreateParentAsync);
        CreateBlankSpaceCommand =
            new AsyncRelayCommand(CreateBlankSpaceAsync);
        OpenCreatedSpaceCommand =
            new AsyncRelayCommand(OpenCreatedSpaceAsync, () => CanOpenCreatedSpace);
    }

    public ObservableCollection<DataSpaceCatalogItemViewModel> Spaces { get; } = [];

    public IReadOnlyList<DataSpaceNamespaceIntentOption>
        NamespaceIntentOptions { get; }

    public IAsyncRelayCommand RefreshCatalogCommand { get; }

    public IAsyncRelayCommand ChooseCreateParentCommand { get; }

    public IAsyncRelayCommand CreateBlankSpaceCommand { get; }

    public IAsyncRelayCommand OpenCreatedSpaceCommand { get; }

    public string TabTitle { get; }
    public string TabAutomationName { get; }
    public string Heading { get; }
    public string Description { get; }
    public string CurrentHeading { get; }
    public string NameLabel { get; }
    public string IdLabel { get; }
    public string RootLabel { get; }
    public string DatabaseLabel { get; }
    public string LogsLabel { get; }
    public string WorkLabel { get; }
    public string RefreshCatalogLabel { get; }
    public string CatalogHeading { get; }
    public string CatalogDescription { get; }
    public string CatalogEmptyMessage { get; }
    public string CreateHeading { get; }
    public string CreateDescription { get; }
    public string DisplayNameLabel { get; }
    public string DisplayNamePlaceholder { get; }
    public string ParentDirectoryLabel { get; }
    public string ParentDirectoryPlaceholder { get; }
    public string DirectoryNameLabel { get; }
    public string DirectoryNamePlaceholder { get; }
    public string NamespaceIntentLabel { get; }
    public string BootstrapWarning { get; }
    public string BootstrapConfirmLabel { get; }
    public string ChooseFolderLabel { get; }
    public string CreateSpaceLabel { get; }
    public string OpenCreatedSpaceLabel { get; }
    public string CurrentSpaceName { get; }
    public string CurrentSpaceId { get; }
    public string RootDirectory { get; }
    public string DatabasePath { get; }
    public string LogsDirectory { get; }
    public string WorkDirectory { get; }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanEditNamespace));
                OnPropertyChanged(nameof(CanCreateSpace));
                NotifyOpenAvailability();
            }
        }
    }

    public string CreateDisplayName
    {
        get => _createDisplayName;
        set
        {
            if (SetProperty(ref _createDisplayName, value))
            {
                OnPropertyChanged(nameof(CanCreateSpace));
            }
        }
    }

    public string CreateParentDirectory
    {
        get => _createParentDirectory;
        set
        {
            if (SetProperty(ref _createParentDirectory, value))
            {
                unchecked { _createParentRevision++; }
                OnPropertyChanged(nameof(CanCreateSpace));
            }
        }
    }

    public string CreateDirectoryName
    {
        get => _createDirectoryName;
        set
        {
            if (SetProperty(ref _createDirectoryName, value))
            {
                OnPropertyChanged(nameof(CanCreateSpace));
            }
        }
    }

    public DataSpaceNamespaceIntentOption? SelectedNamespaceIntent
    {
        get => _selectedNamespaceIntent;
        set
        {
            if (SetProperty(ref _selectedNamespaceIntent, value))
            {
                CreateBootstrapConfirmed = false;
                UpdateCreationGuidance();
                OnPropertyChanged(nameof(CanCreateSpace));
            }
        }
    }

    public bool CreateBootstrapConfirmed
    {
        get => _createBootstrapConfirmed;
        set
        {
            if (SetProperty(ref _createBootstrapConfirmed, value && CanEditNamespace
                && BootstrapConfirmationVisibility == Visibility.Visible))
            {
                OnPropertyChanged(nameof(CanCreateSpace));
            }
        }
    }

    public string CatalogStateText
    {
        get => _catalogStateText;
        private set => SetProperty(ref _catalogStateText, value);
    }

    public string CatalogReasonCode
    {
        get => _catalogReasonCode;
        private set => SetProperty(ref _catalogReasonCode, value);
    }

    public string CreateBlockedText
    {
        get => _createBlockedText;
        private set => SetProperty(ref _createBlockedText, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string CreatedSpaceSummary
    {
        get => _createdSpaceSummary;
        private set => SetProperty(ref _createdSpaceSummary, value);
    }

    public Visibility CreatedSpaceSummaryVisibility
    {
        get => _createdSpaceSummaryVisibility;
        private set
        {
            if (SetProperty(
                ref _createdSpaceSummaryVisibility,
                value))
            {
                OnPropertyChanged(nameof(CanOpenCreatedSpace));
            }
        }
    }

    public Visibility BootstrapConfirmationVisibility
    {
        get => _bootstrapConfirmationVisibility;
        private set => SetProperty(
            ref _bootstrapConfirmationVisibility,
            value);
    }

    public Visibility CatalogEmptyVisibility
    {
        get => _catalogEmptyVisibility;
        private set => SetProperty(ref _catalogEmptyVisibility, value);
    }

    public Visibility CreateBlockedVisibility
    {
        get => _createBlockedVisibility;
        private set => SetProperty(ref _createBlockedVisibility, value);
    }

    public bool CanEditNamespace => _pageActive && !IsBusy;

    public bool CanCreateSpace =>
        CanEditNamespace
        && RequiredNamespaceIntent is { } required
        && SelectedNamespaceIntent == required
        && (required.Value == ManagedSpaceNamespaceIntent.ExistingNamespace || CreateBootstrapConfirmed)
        && !string.IsNullOrWhiteSpace(CreateDisplayName)
        && Path.IsPathFullyQualified(CreateParentDirectory)
        && !string.IsNullOrWhiteSpace(CreateDirectoryName);

    public bool CanOpenCreatedSpace =>
        _pageActive && !IsBusy && _createdSpace is { Ready: true };

    private void NotifyOpenAvailability()
    {
        OnPropertyChanged(nameof(CanOpenCreatedSpace));
        OpenCreatedSpaceCommand.NotifyCanExecuteChanged();
        foreach (var item in Spaces)
            item.OpenCommand.NotifyCanExecuteChanged();
    }

    public async Task ActivateAsync()
    {
        ActivatePage();
        if (_activated)
        {
            return;
        }

        _activated = true;
        await RefreshCatalogAsync();
    }

    public void ActivatePage()
    {
        _pageActive = true;
        _pageLifetime ??= new CancellationTokenSource();
        OnPropertyChanged(nameof(CanEditNamespace));
        OnPropertyChanged(nameof(CanCreateSpace));
        NotifyOpenAvailability();
    }

    public void DeactivatePage()
    {
        _pageActive = false;
        OnPropertyChanged(nameof(CanEditNamespace));
        CreateBootstrapConfirmed = false;
        OnPropertyChanged(nameof(CanCreateSpace));
        unchecked { _offlineCheckVersion++; }
        _activeOfflineCheckItem?.ClearOfflineCheck();
        _activeOfflineCheckItem = null;
        CancellationTokenSource? lifetime = _pageLifetime;
        _pageLifetime = null;
        lifetime?.Cancel();
        lifetime?.Dispose();
        NotifyOpenAvailability();
    }

    private async Task RefreshCatalogAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await LoadCatalogCoreAsync(CancellationToken.None);
            StatusMessage = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.DataSpacesCatalogLoadedFormat),
                Spaces.Count);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = _strings.Get(UiTextKey.DataSpacesOperationCancelled);
        }
        catch (Exception exception)
        {
            StatusMessage = FailureText(
                UiTextKey.DataSpacesCatalogLoadFailedFormat,
                ErrorCode(exception, "space.catalog.load_failed"));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadCatalogCoreAsync(CancellationToken cancellationToken)
    {
        CreateBootstrapConfirmed = false;
        SpaceCatalogSnapshot snapshot;
        try
        {
            snapshot = await _backend.ReadCatalogAsync(cancellationToken);
        }
        catch
        {
            // A failed read provides no basis for a namespace creation decision.
            _catalogSnapshot = null;
            ApplyNamespaceDefaults();
            throw;
        }
        _catalogSnapshot = snapshot;
        int catalogVersion = unchecked(++_catalogVersion);
        unchecked { _offlineCheckVersion++; }
        _activeOfflineCheckItem?.ClearOfflineCheck();
        _activeOfflineCheckItem = null;
        CatalogStateText = NamespaceStateText(snapshot.NamespaceState);
        CatalogReasonCode = snapshot.ReasonCode;
        Spaces.Clear();
        foreach (SpaceCatalogEntry entry in snapshot.Entries)
        {
            Spaces.Add(new DataSpaceCatalogItemViewModel(
                entry,
                _strings,
                OpenCatalogItemAsync,
                CanOpenCatalogItem,
                item => CheckOfflineRootAsync(item),
                item => RenameSpaceAsync(item),
                item => RecoverRenameAsync(item),
                _currentManagedSpaceId,
                catalogVersion));
        }

        if (_createdSpace is { } created)
        {
            var current = Spaces.FirstOrDefault(item => item.SpaceId == created.Id);
            _createdSpace = (created.Id, current?.DisplayName ?? created.Name, current?.CanOpen == true);
        }

        CatalogEmptyVisibility = Spaces.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        ApplyNamespaceDefaults();
    }

    private async Task CheckOfflineRootAsync(
        DataSpaceCatalogItemViewModel item)
    {
        if (item.CatalogVersion != _catalogVersion
            || !Spaces.Contains(item)
            || !_pageActive
            || _pageLifetime is not CancellationTokenSource pageLifetime)
        {
            return;
        }

        int catalogVersion = item.CatalogVersion;
        CancellationToken pageToken = pageLifetime.Token;
        int operation = unchecked(++_offlineCheckVersion);
        if (!ReferenceEquals(_activeOfflineCheckItem, item))
        {
            _activeOfflineCheckItem?.ClearOfflineCheck();
        }
        _activeOfflineCheckItem = item;
        item.ClearOfflineCheck();
        try
        {
            string? candidate = await _folderPicker.PickFolderAsync(
                _chooseOfflineRootTitle,
                pageToken);
            if (!IsCurrentOfflineCheck(
                    item,
                    operation,
                    catalogVersion))
            {
                return;
            }
            if (string.IsNullOrWhiteSpace(candidate))
            {
                string cancelled = _strings.Get(
                    UiTextKey.DataSpacesOfflineRootCancelled);
                item.SetOfflineCheck(
                    cancelled,
                    string.Empty,
                    OfflineSpaceRootCheckState.Unknown);
                StatusMessage = cancelled;
                return;
            }

            OfflineSpaceRootCheckResult result =
                await Task.Run(
                    async () =>
                        await _backend.CheckOfflineRootAsync(
                            item.SpaceId,
                            candidate,
                            pageToken),
                    pageToken);
            if (!IsCurrentOfflineCheck(
                    item,
                    operation,
                    catalogVersion))
            {
                return;
            }

            string stateText = result.State switch
            {
                OfflineSpaceRootCheckState.Matched =>
                    _strings.Get(
                        UiTextKey.DataSpacesOfflineRootMatched),
                OfflineSpaceRootCheckState.Mismatch =>
                    _strings.Get(
                        UiTextKey.DataSpacesOfflineRootMismatch),
                _ => _strings.Get(
                    UiTextKey.DataSpacesOfflineRootUnknown)
            };
            string details = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.DataSpacesOfflineRootDetailsFormat),
                result.ObservedCanonicalRoot ?? candidate,
                result.ReasonCode);
            item.SetOfflineCheck(
                stateText + Environment.NewLine + details,
                result.ReasonCode,
                result.State);
            StatusMessage = stateText;
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentOfflineCheck(
                    item,
                    operation,
                    catalogVersion))
            {
                string cancelled = _strings.Get(
                    UiTextKey.DataSpacesOfflineRootCancelled);
                item.SetOfflineCheck(
                    cancelled,
                    string.Empty,
                    OfflineSpaceRootCheckState.Unknown);
                StatusMessage = cancelled;
            }
        }
        catch (Exception exception)
        {
            if (IsCurrentOfflineCheck(
                    item,
                    operation,
                    catalogVersion))
            {
                string reason = ErrorCode(
                    exception,
                    "space.offline_root.check_failed");
                string failure = string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(
                        UiTextKey.DataSpacesOfflineRootFailedFormat),
                    reason);
                item.SetOfflineCheck(
                    failure,
                    reason,
                    OfflineSpaceRootCheckState.Unknown);
                StatusMessage = failure;
            }
        }
    }

    private bool IsCurrentOfflineCheck(
        DataSpaceCatalogItemViewModel item,
        int operation,
        int catalogVersion) =>
        operation == _offlineCheckVersion
        && catalogVersion == _catalogVersion
        && item.CatalogVersion == catalogVersion
        && ReferenceEquals(_activeOfflineCheckItem, item)
        && Spaces.Contains(item);

    private async Task ChooseCreateParentAsync()
    {
        if (IsBusy || !_pageActive || _pageLifetime is not { } lifetime)
            return;

        int revision = _createParentRevision;
        CancellationToken token = lifetime.Token;
        bool Current() => !token.IsCancellationRequested
            && ReferenceEquals(_pageLifetime, lifetime)
            && revision == _createParentRevision;

        IsBusy = true;
        try
        {
            string? value = await _folderPicker.PickFolderAsync(
                _strings.Get(UiTextKey.DataSpacesChooseCreateParentTitle),
                token);
            if (Current() && !string.IsNullOrWhiteSpace(value))
            {
                if (ReferenceEquals(StatusMessage, _lastParentPickerError))
                    StatusMessage = string.Empty;
                _lastParentPickerError = null;
                CreateParentDirectory = value;
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelling the picker leaves the typed directory intact.
        }
        catch (Exception exception)
        {
            if (Current())
            {
                _lastParentPickerError = FailureText(
                    UiTextKey.DataSpacesFolderPickFailedFormat,
                    ErrorCode(exception, "desktop.folder_picker_failed"));
                StatusMessage = _lastParentPickerError;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task CreateBlankSpaceAsync()
    {
        if (!CanCreateSpace
            || SelectedNamespaceIntent is not DataSpaceNamespaceIntentOption intent)
        {
            return;
        }

        var request = new ManagedSpaceCreationRequest(
            CreateDisplayName.Trim(), CreateParentDirectory.Trim(), CreateDirectoryName.Trim(), intent.Value);
        IsBusy = true;
        CreateBootstrapConfirmed = false;
        _createdSpace = null;
        CreatedSpaceSummary = string.Empty;
        CreatedSpaceSummaryVisibility = Visibility.Collapsed;
        try
        {
            await using IMediaOperationLease lease =
                _uiWrites.Begin(CancellationToken.None);
            ManagedSpaceCreationResult result =
                await _backend.CreateBlankSpaceAsync(request, CancellationToken.None);
            _createdSpace = (result.SpaceId, result.Context.Descriptor.DisplayName, true);
            CreatedSpaceSummary = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.DataSpacesCreateSucceededFormat),
                result.Context.Descriptor.DisplayName,
                result.SpaceId.ToString(),
                result.Context.DataRoot.CanonicalPath);
            CreatedSpaceSummaryVisibility = Visibility.Visible;
            StatusMessage = CreatedSpaceSummary;
            try
            {
                await LoadCatalogCoreAsync(CancellationToken.None);
            }
            catch (Exception exception)
            {
                StatusMessage = CreatedSpaceSummary
                    + Environment.NewLine
                    + FailureText(
                        UiTextKey.DataSpacesCatalogLoadFailedFormat,
                        ErrorCode(
                            exception,
                            "space.catalog.load_failed"));
            }
        }
        catch (ManagedSpaceCreationServiceException exception)
        {
            StatusMessage = CreationFailureText(exception);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = _strings.Get(UiTextKey.DataSpacesOperationCancelled);
        }
        catch (Exception exception)
        {
            StatusMessage = FailureText(
                UiTextKey.DataSpacesCreateFailedFormat,
                ErrorCode(exception, "space.creation.failed"));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private Task OpenCreatedSpaceAsync() =>
        CanOpenCreatedSpace && _createdSpace is { } created
            ? OpenSpaceAsync(created.Id, created.Name)
            : Task.CompletedTask;

    private bool CanOpenCatalogItem(DataSpaceCatalogItemViewModel item) =>
        !IsBusy && item.CanOpen
        && _pageLifetime is { } lifetime
        && IsCurrentCatalogItem(item, item.CatalogVersion, lifetime);

    private Task OpenCatalogItemAsync(DataSpaceCatalogItemViewModel item) =>
        CanOpenCatalogItem(item)
            ? OpenSpaceAsync(item.SpaceId, item.DisplayName)
            : Task.CompletedTask;

    private async Task RenameSpaceAsync(
        DataSpaceCatalogItemViewModel item)
    {
        if (IsBusy
            || !item.CanRename
            || _currentManagedSpaceId is not SpaceId currentSpaceId
            || _pageLifetime is not CancellationTokenSource lifetime
            || !IsCurrentCatalogItem(
                item,
                item.CatalogVersion,
                lifetime))
        {
            return;
        }

        int catalogVersion = item.CatalogVersion;
        IsBusy = true;
        try
        {
            string? candidate =
                await _renameDialogs.PromptDisplayNameAsync(
                    new ManagedSpaceRenameNameRequest(
                        CurrentSpaceName,
                        currentSpaceId,
                        item.DisplayName,
                        item.SpaceId,
                        item.RootPath),
                    lifetime.Token);
            if (!IsCurrentRenameSession(
                    item,
                    catalogVersion,
                    currentSpaceId,
                    lifetime))
            {
                return;
            }
            if (candidate is null)
            {
                return;
            }

            ManagedSpaceRenamePreview preview =
                await _backend.PreviewRenameAsync(
                    currentSpaceId,
                    item.SpaceId,
                    candidate,
                    lifetime.Token);
            if (!IsCurrentRenameSession(
                    item,
                    catalogVersion,
                    currentSpaceId,
                    lifetime)
                || preview.CurrentSpaceId != currentSpaceId
                || preview.TargetSpaceId != item.SpaceId
                || preview.NewDisplayName != candidate
                || !preview.CanApply)
            {
                if (IsCurrentRenameSession(
                        item,
                        catalogVersion,
                        currentSpaceId,
                        lifetime))
                {
                    StatusMessage = _strings.Get(
                        UiTextKey.DataSpacesRenamePreviewChanged);
                }
                await RefreshCatalogAfterRenameStateChangeAsync(
                    lifetime,
                    catalogVersion);
                return;
            }

            bool confirmed =
                await _renameDialogs.ConfirmRenameAsync(
                    preview,
                    CurrentSpaceName,
                    lifetime.Token);
            if (!IsCurrentRenameSession(
                    item,
                    catalogVersion,
                    currentSpaceId,
                    lifetime))
            {
                return;
            }
            if (!confirmed)
            {
                return;
            }

            await using IMediaOperationLease lease =
                _uiWrites.Begin(lifetime.Token);
            ManagedSpaceRenameResult result =
                await _backend.RenameAsync(
                    preview.ToRequest(),
                    lease.CancellationToken);
            if (!IsCurrentRenameSession(
                    item,
                    catalogVersion,
                    currentSpaceId,
                    lifetime))
            {
                return;
            }
            await PublishRenameResultAsync(
                result,
                preview.OperationId,
                preview.TargetSpaceId,
                currentSpaceId,
                lifetime,
                catalogVersion,
                recovery: false);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentRenameSession(
                    item,
                    catalogVersion,
                    currentSpaceId,
                    lifetime))
            {
                StatusMessage = _strings.Get(
                    UiTextKey.DataSpacesOperationCancelled);
            }
        }
        catch (Exception exception)
        {
            if (IsCurrentRenameSession(
                    item,
                    catalogVersion,
                    currentSpaceId,
                    lifetime))
            {
                string code = ErrorCode(
                    exception,
                    "space.rename.failed");
                StatusMessage = code ==
                    "space.rename.recovery_required"
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(
                            UiTextKey.DataSpacesRenameRecoveryRequiredFormat),
                        code)
                    : FailureText(
                        UiTextKey.DataSpacesRenameFailedFormat,
                        code);
                await RefreshCatalogAfterRenameStateChangeAsync(
                    lifetime,
                    catalogVersion);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RecoverRenameAsync(
        DataSpaceCatalogItemViewModel item)
    {
        if (IsBusy
            || !item.CanRecoverRename
            || item.PendingRename is not
                PendingManagedSpaceRename pending
            || _currentManagedSpaceId is not SpaceId currentSpaceId
            || _pageLifetime is not CancellationTokenSource lifetime
            || !IsCurrentCatalogItem(
                item,
                item.CatalogVersion,
                lifetime))
        {
            return;
        }

        int catalogVersion = item.CatalogVersion;
        IsBusy = true;
        try
        {
            ManagedSpaceRenameRecoveryPreview? preview =
                await _backend.PreviewRenameRecoveryAsync(
                    currentSpaceId,
                    item.SpaceId,
                    pending.OperationId,
                    lifetime.Token);
            if (!IsCurrentRenameSession(
                    item,
                    catalogVersion,
                    currentSpaceId,
                    lifetime))
            {
                return;
            }
            if (preview is null
                || !preview.CanRecover
                || preview.OperationId
                    != pending.OperationId
                || preview.TargetSpaceId != item.SpaceId
                || preview.IntentSha256.Length != 64)
            {
                StatusMessage =
                    _strings.Get(
                        UiTextKey.DataSpacesRenameRecoveryUnavailable)
                    + (preview is null
                        ? string.Empty
                        : Environment.NewLine
                            + preview.StateCode);
                return;
            }

            bool confirmed =
                await _renameDialogs.ConfirmRecoveryAsync(
                    preview,
                    CurrentSpaceName,
                    lifetime.Token);
            if (!IsCurrentRenameSession(
                    item,
                    catalogVersion,
                    currentSpaceId,
                    lifetime))
            {
                StatusMessage = _strings.Get(
                    UiTextKey.DataSpacesRenamePreviewChanged);
                return;
            }
            if (!confirmed)
            {
                return;
            }

            await using IMediaOperationLease lease =
                _uiWrites.Begin(lifetime.Token);
            ManagedSpaceRenameResult result =
                await _backend.RecoverRenameAsync(
                    preview.ToRequest(),
                    lease.CancellationToken);
            if (!IsCurrentRenameSession(
                    item,
                    catalogVersion,
                    currentSpaceId,
                    lifetime))
            {
                return;
            }
            await PublishRenameResultAsync(
                result,
                preview.OperationId,
                preview.TargetSpaceId,
                currentSpaceId,
                lifetime,
                catalogVersion,
                recovery: true);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentRenameSession(
                    item,
                    catalogVersion,
                    currentSpaceId,
                    lifetime))
            {
                StatusMessage = _strings.Get(
                    UiTextKey.DataSpacesOperationCancelled);
            }
        }
        catch (Exception exception)
        {
            if (IsCurrentRenameSession(
                    item,
                    catalogVersion,
                    currentSpaceId,
                    lifetime))
            {
                string code = ErrorCode(
                    exception,
                    "space.rename.recovery_failed");
                StatusMessage = code ==
                    "space.rename.recovery_required"
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(
                            UiTextKey.DataSpacesRenameRecoveryRequiredFormat),
                        code)
                    : FailureText(
                        UiTextKey.DataSpacesRenameFailedFormat,
                        code);
                await RefreshCatalogAfterRenameStateChangeAsync(
                    lifetime,
                    catalogVersion);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool IsCurrentRenameSession(
        DataSpaceCatalogItemViewModel item,
        int catalogVersion,
        SpaceId currentSpaceId,
        CancellationTokenSource lifetime) =>
        currentSpaceId == _currentManagedSpaceId
        && IsCurrentCatalogItem(
            item,
            catalogVersion,
            lifetime);

    private bool IsCurrentCatalogItem(
        DataSpaceCatalogItemViewModel item,
        int catalogVersion,
        CancellationTokenSource lifetime) =>
        _pageActive
        && !lifetime.IsCancellationRequested
        && ReferenceEquals(_pageLifetime, lifetime)
        && item.CatalogVersion == _catalogVersion
        && catalogVersion == _catalogVersion
        && Spaces.Contains(item);

    private async Task PublishRenameResultAsync(
        ManagedSpaceRenameResult result,
        Guid expectedOperationId,
        SpaceId expectedTargetSpaceId,
        SpaceId currentSpaceId,
        CancellationTokenSource lifetime,
        int catalogVersion,
        bool recovery)
    {
        string message;
        if (result.Completed
            && result.TargetSpaceId.IsAssigned
            && result.OperationId == expectedOperationId
            && result.OperationId != Guid.Empty
            && result.TargetSpaceId == expectedTargetSpaceId)
        {
            message = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    recovery
                        ? UiTextKey.DataSpacesRenameRecoverySucceededFormat
                        : UiTextKey.DataSpacesRenameSucceededFormat),
                result.NewDisplayName,
                result.TargetSpaceId);
        }
        else if (result.RecoveryRequired)
        {
            message = string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.DataSpacesRenameRecoveryRequiredFormat),
                result.Code);
        }
        else
        {
            message = FailureText(
                UiTextKey.DataSpacesRenameFailedFormat,
                result.Code);
        }

        try
        {
            await LoadCatalogCoreAsync(lifetime.Token);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException)
        {
            message += Environment.NewLine
                + FailureText(
                    UiTextKey.DataSpacesCatalogLoadFailedFormat,
                    ErrorCode(
                        exception,
                        "space.catalog.load_failed"));
        }
        if (_pageActive
            && !lifetime.IsCancellationRequested
            && ReferenceEquals(_pageLifetime, lifetime)
            && currentSpaceId == _currentManagedSpaceId)
        {
            StatusMessage = message;
        }
    }

    private async Task RefreshCatalogAfterRenameStateChangeAsync(
        CancellationTokenSource lifetime,
        int catalogVersion)
    {
        if (!_pageActive
            || lifetime.IsCancellationRequested
            || !ReferenceEquals(_pageLifetime, lifetime)
            || catalogVersion != _catalogVersion)
        {
            return;
        }
        try
        {
            await LoadCatalogCoreAsync(lifetime.Token);
        }
        catch (Exception)
        {
            // Preserve the operation-specific failure already shown.
        }
    }

    private async Task OpenSpaceAsync(
        SpaceId spaceId,
        string displayName)
    {
        if (IsBusy || !_pageActive || _pageLifetime is not { } lifetime)
        {
            return;
        }

        bool CurrentPage() => _pageActive && ReferenceEquals(_pageLifetime, lifetime);
        IsBusy = true;
        try
        {
            if (!CurrentPage())
                return;
            await using IMediaOperationLease lease =
                _uiWrites.Begin(CancellationToken.None);
            ManagedSpaceLaunchRequestResult result =
                await _backend.RequestOpenAsync(
                    spaceId,
                    CancellationToken.None);
            if (!CurrentPage())
                return;
            StatusMessage = result.Requested
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.DataSpacesOpenRequestedFormat),
                    displayName,
                    spaceId)
                : FailureText(
                    UiTextKey.DataSpacesOpenFailedFormat,
                    result.ErrorCode ?? "space.open.failed");
        }
        catch (OperationCanceledException)
        {
            if (CurrentPage())
                StatusMessage = _strings.Get(UiTextKey.DataSpacesOperationCancelled);
        }
        catch (Exception exception)
        {
            if (!CurrentPage())
                return;
            StatusMessage = FailureText(
                UiTextKey.DataSpacesOpenFailedFormat,
                ErrorCode(exception, "space.open.failed"));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private DataSpaceNamespaceIntentOption? RequiredNamespaceIntent =>
        _catalogSnapshot?.NamespaceState switch
        {
            SpaceCatalogNamespaceState.Healthy => NamespaceIntentOptions[0],
            SpaceCatalogNamespaceState.Missing
                or SpaceCatalogNamespaceState.NotInitialized
                or SpaceCatalogNamespaceState.Unknown => NamespaceIntentOptions[1],
            _ => null
        };

    private void ApplyNamespaceDefaults()
    {
        CreateBootstrapConfirmed = false;
        SelectedNamespaceIntent = RequiredNamespaceIntent;
        UpdateCreationGuidance();
    }

    private void UpdateCreationGuidance()
    {
        var required = RequiredNamespaceIntent;
        bool matches = required is not null && SelectedNamespaceIntent == required;
        BootstrapConfirmationVisibility =
            matches && required?.Value == ManagedSpaceNamespaceIntent.BootstrapNewNamespace
                ? Visibility.Visible
                : Visibility.Collapsed;
        CreateBlockedText = required switch
        {
            null when _catalogSnapshot is null =>
                _strings.Get(UiTextKey.DataSpacesCreateRefreshRequired),
            null => string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.DataSpacesNamespaceCreateBlockedFormat),
                CatalogStateText,
                CatalogReasonCode),
            _ when !matches => string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.DataSpacesIntentRequiredFormat),
                required.Label),
            _ => string.Empty
        };
        CreateBlockedVisibility = matches ? Visibility.Collapsed : Visibility.Visible;
    }

    private string NamespaceStateText(SpaceCatalogNamespaceState state) =>
        state switch
        {
            SpaceCatalogNamespaceState.Healthy =>
                _strings.Get(UiTextKey.DataSpacesNamespaceHealthy),
            SpaceCatalogNamespaceState.Missing =>
                _strings.Get(UiTextKey.DataSpacesNamespaceMissing),
            SpaceCatalogNamespaceState.NotInitialized =>
                _strings.Get(
                    UiTextKey.DataSpacesNamespaceNotInitialized),
            SpaceCatalogNamespaceState.Incomplete =>
                _strings.Get(UiTextKey.DataSpacesNamespaceIncomplete),
            SpaceCatalogNamespaceState.Corrupt =>
                _strings.Get(UiTextKey.DataSpacesNamespaceCorrupt),
            SpaceCatalogNamespaceState.Unsupported =>
                _strings.Get(UiTextKey.DataSpacesNamespaceUnsupported),
            SpaceCatalogNamespaceState.Changed =>
                _strings.Get(UiTextKey.DataSpacesNamespaceChanged),
            _ => _strings.Get(UiTextKey.DataSpacesNamespaceUnknown)
        };

    private string CreationFailureText(
        ManagedSpaceCreationServiceException exception)
    {
        var lines = new List<string>
        {
            FailureText(
                UiTextKey.DataSpacesCreateFailedFormat,
                exception.Code),
            string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.DataSpacesCreationFactsFormat),
                exception.Facts.Phase,
                exception.Facts.RegistrationState,
                exception.Facts.InitializationState,
                BoolText(exception.Facts.DatabaseWritersClosed),
                BoolText(exception.Facts.LeaseReleased)),
        };
        if (exception.Facts.Context is SpaceContext context)
        {
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.DataSpacesAppliedIdentityFormat),
                context.SpaceId.ToString(),
                context.DataRoot.CanonicalPath));
        }

        lines.Add(string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.DataSpacesKnownOwnedPathsCountFormat),
            exception.Facts.KnownOwnedPaths.Count));
        return string.Join(Environment.NewLine, lines);
    }

    private string FailureText(string formatKey, params object[] arguments) =>
        string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(formatKey),
            arguments);

    private string BoolText(bool? value) =>
        value switch
        {
            true => _strings.Get(UiTextKey.DataSpacesYes),
            false => _strings.Get(UiTextKey.DataSpacesNo),
            _ => _strings.Get(UiTextKey.DataSpacesUnknownValue)
        };

    private static string ErrorCode(Exception exception, string fallback) =>
        exception switch
        {
            ManagedSpaceCreationServiceException creation => creation.Code,
            MediaOperationRejectedException => "desktop.ui_writes_stopped",
            ManagedSpaceRenameException rename => rename.Code,
            SpaceClaimException space => space.Code,
            ManagedDirectorySettingsException settings => settings.Code,
            _ => fallback
        };
}
