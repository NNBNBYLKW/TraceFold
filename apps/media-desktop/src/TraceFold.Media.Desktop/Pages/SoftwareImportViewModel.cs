using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Pages;

/// <summary>
/// Owns one software-import dialog interaction. It consumes the import service
/// selected by the current Host and never mints a lease or handles package paths.
/// </summary>
public sealed partial class SoftwareImportViewModel : ObservableObject
{
    private readonly ISoftwarePackageImportService _import;
    private readonly ISoftwarePackageInspector _inspector;
    private readonly IFilePathPicker _filePicker;
    private readonly IFolderPicker _folderPicker;
    private readonly IUiStringProvider _strings;
    private readonly IUiWriteGate? _uiWrites;
    private readonly ILogger<SoftwareImportViewModel>? _logger;
    private readonly object _operationSync = new();
    private readonly object _idleSync = new();
    private SoftwarePackagePreview? _preview;
    private PreparedSource? _replacement;
    private bool _mustConfirmRetainedSource;
    private IReadOnlyList<string> _directoryPaths = [];
    private IReadOnlyList<string> _executableLaunchFiles = [];
    private IReadOnlySet<string> _filePathSet =
        new HashSet<string>(StringComparer.Ordinal);
    private IReadOnlySet<string> _directoryPathSet =
        new HashSet<string>(StringComparer.Ordinal);
    private Guid _importOperationId;
    private long _inputGeneration;
    private long _operationInputGeneration = -1;
    private bool _hasAttempted;
    private bool _commitOutcomeUnknown;
    private bool _cleanupPending;
    private SoftwareImportReceipt? _committedReceipt;
    private SoftwareImportException? _activeFailure;
    private IAsyncDisposable? _retainedResource;
    private string? _lastErrorCode;
    private TaskCompletionSource<bool>? _idleCompletion;

    public SoftwareImportViewModel(
        ISoftwarePackageImportService import,
        ISoftwarePackageInspector inspector,
        IFilePathPicker filePicker,
        IFolderPicker folderPicker,
        IUiStringProvider strings,
        IUiWriteGate? uiWrites = null,
        ILogger<SoftwareImportViewModel>? logger = null)
    {
        _import = import ?? throw new ArgumentNullException(nameof(import));
        _inspector = inspector
            ?? throw new ArgumentNullException(nameof(inspector));
        _filePicker = filePicker
            ?? throw new ArgumentNullException(nameof(filePicker));
        _folderPicker = folderPicker
            ?? throw new ArgumentNullException(nameof(folderPicker));
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        _uiWrites = uiWrites;
        _logger = logger;
    }

    public ObservableCollection<SoftwareLaunchEntryEditorViewModel>
        LaunchEntries { get; } = [];

    public IReadOnlyList<SoftwarePackageEntry> Inventory
    {
        get;
        private set;
    } = [];

    public IReadOnlyList<SoftwareImportTreeNodeViewModel> InventoryTree
    {
        get;
        private set;
    } = [];

    public IReadOnlyList<string> RelativeFiles
    {
        get;
        private set;
    } = [];

    public string Title => _strings.Get(UiTextKey.SoftwareImportTitle);

    public string Description =>
        _strings.Get(UiTextKey.SoftwareImportDescription);

    public string TargetSpaceHeading =>
        _strings.Get(UiTextKey.SoftwareImportTargetSpaceHeading);

    public string TargetSpaceNameLabel =>
        _strings.Get(UiTextKey.SoftwareImportTargetSpaceNameLabel);

    public string TargetSpaceIdLabel =>
        _strings.Get(UiTextKey.SoftwareImportTargetSpaceIdLabel);

    public string TargetSpaceHelp =>
        _strings.Get(UiTextKey.SoftwareImportTargetSpaceHelp);

    public string ChooseZipLabel =>
        _strings.Get(UiTextKey.SoftwareImportChooseZip);

    public string ChooseFolderLabel =>
        _strings.Get(UiTextKey.SoftwareImportChooseFolder);

    public string ChooseSourcePrompt =>
        _strings.Get(UiTextKey.SoftwareImportChooseSourcePrompt);

    public string PreviewHeading =>
        _strings.Get(UiTextKey.SoftwareImportPreviewHeading);

    public string InventoryTreeHeading =>
        _strings.Get(UiTextKey.SoftwareImportInventoryHeading);

    public string InventoryTreeHelp =>
        _strings.Get(UiTextKey.SoftwareImportInventoryHelp);

    public string DisplayNameLabel =>
        _strings.Get(UiTextKey.SoftwareImportDisplayNameLabel);

    public string DisplayNamePlaceholder =>
        _strings.Get(UiTextKey.SoftwareImportDisplayNamePlaceholder);

    public string LaunchEntriesHeading =>
        _strings.Get(UiTextKey.SoftwareImportLaunchEntriesHeading);

    public string LaunchEntriesHelp =>
        _strings.Get(UiTextKey.SoftwareImportLaunchEntriesHelp);

    public string AddLaunchEntryLabel =>
        _strings.Get(UiTextKey.SoftwareImportAddLaunchEntry);

    public string NoLaunchEntriesText =>
        _strings.Get(UiTextKey.SoftwareImportNoLaunchEntries);

    public string LaunchFileLabel =>
        _strings.Get(UiTextKey.SoftwareImportLaunchFileLabel);

    public string ArgumentsLabel =>
        _strings.Get(UiTextKey.SoftwareImportArgumentsLabel);

    public string ArgumentsPlaceholder =>
        _strings.Get(UiTextKey.SoftwareImportArgumentsPlaceholder);

    public string WorkingDirectoryLabel =>
        _strings.Get(UiTextKey.SoftwareImportWorkingDirectoryLabel);

    public string WorkingDirectoryPlaceholder =>
        _strings.Get(UiTextKey.SoftwareImportWorkingDirectoryPlaceholder);

    public string PrimaryActionLabel => _commitOutcomeUnknown
        ? _strings.Get(UiTextKey.SoftwareImportQuery)
        : _strings.Get(UiTextKey.SoftwareImportSubmit);

    public string SecondaryActionLabel => IsBusy
        ? _strings.Get(UiTextKey.CommonCancel)
        : IsCommitted
            ? _strings.Get(UiTextKey.SoftwareImportClose)
            : _strings.Get(UiTextKey.CommonCancel);

    public string OperationIdentityText =>
        _importOperationId == Guid.Empty
            ? string.Empty
            : string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SoftwareImportOperationFormat),
                _importOperationId.ToString("D"));

    public Guid ImportOperationId => _importOperationId;

    public SoftwarePackagePreview? Preview => _preview;

    [ObservableProperty]
    public partial string DisplayName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string ValidationMessage { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string PreviewSourceText { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string PreviewCountsText { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string PreviewBytesText { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial string PreviewInventoryText { get; private set; } =
        string.Empty;

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    public bool IsCommitted => _committedReceipt is not null;

    public bool CommitOutcomeUnknown => _commitOutcomeUnknown;

    public bool CleanupPending => _cleanupPending;

    public bool WasCancelled { get; private set; }

    public string? LastErrorCode => _lastErrorCode;

    public SoftwareImportReceipt? CommittedReceipt => _committedReceipt;

    public SoftwareImportException? ActiveFailure => _activeFailure;

    /// <summary>
    /// Same-Host service/retained owner reported by the import exception. The UI
    /// keeps this reference reachable but never disposes the shared Host service.
    /// </summary>
    public IAsyncDisposable? RetainedResource => _retainedResource;

    private bool CanChangeDraft => !IsBusy && !IsCommitted && !_commitOutcomeUnknown;

    private bool NeedsSourceDecision => _replacement is not null || _mustConfirmRetainedSource;

    public bool CanEdit => CanChangeDraft && !NeedsSourceDecision;

    public bool CanChooseSource =>
        CanChangeDraft && _replacement is null && _importOperationId == Guid.Empty;

    public Visibility KeepDraftVisibility => NeedsSourceDecision
        ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ReplaceDraftVisibility => _replacement is not null
        ? Visibility.Visible : Visibility.Collapsed;

    public string KeepDraftLabel => _strings.Get(UiTextKey.SoftwareImportKeepDraft);

    public string ReplaceDraftLabel => _strings.Get(UiTextKey.SoftwareImportReplaceDraft);

    private bool CanKeepDraft() => CanChangeDraft && NeedsSourceDecision;

    private bool CanReplaceDraft() => CanChangeDraft && _replacement is not null;

    [RelayCommand(CanExecute = nameof(CanKeepDraft))]
    private void KeepDraft()
    {
        if (!CanKeepDraft())
            return;

        _replacement = null;
        _mustConfirmRetainedSource = false;
        StatusMessage = _strings.Get(UiTextKey.SoftwareImportDraftRetained);
        NotifyOperationState();
    }

    [RelayCommand(CanExecute = nameof(CanReplaceDraft))]
    private void ReplaceDraft()
    {
        if (!CanReplaceDraft() || _replacement is not { } replacement)
            return;

        IsBusy = true;
        try
        {
            ApplyPreview(replacement);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public bool HasPreview => _preview is not null;

    public bool HasLaunchEntries => LaunchEntries.Count > 0;

    public Visibility BusyVisibility => IsBusy
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility PreviewVisibility => HasPreview
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility LaunchEntriesEmptyVisibility => HasLaunchEntries
        ? Visibility.Collapsed
        : Visibility.Visible;

    public bool CanAddLaunchEntry =>
        CanEdit && _preview is not null && LaunchEntries.Count < 32;

    public Task WaitForActiveOperationAsync()
    {
        lock (_idleSync)
        {
            return _idleCompletion?.Task ?? Task.CompletedTask;
        }
    }

    public void RequestCancellation()
    {
        if (IsCommitted)
        {
            return;
        }

        ChooseZipCommand.Cancel();
        ChooseFolderCommand.Cancel();
        SubmitCommand.Cancel();
        if (IsBusy)
        {
            if (!_commitOutcomeUnknown)
            {
                StatusMessage =
                    _strings.Get(UiTextKey.SoftwareImportCancelling);
            }
        }
        else if (!_commitOutcomeUnknown)
        {
            MarkCancelled();
        }
    }

    public void MarkCancelled()
    {
        if (IsCommitted || _commitOutcomeUnknown)
        {
            return;
        }

        WasCancelled = true;
        if (!_commitOutcomeUnknown)
        {
            StatusMessage = _strings.Get(UiTextKey.SoftwareImportCancelled);
        }
    }

    [RelayCommand(CanExecute = nameof(CanChooseSourceNow))]
    public async Task ChooseZipAsync(CancellationToken cancellationToken)
    {
        await ChooseSourceAsync(
            SoftwarePackageSourceKind.ZipArchive,
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanChooseSourceNow))]
    public async Task ChooseFolderAsync(CancellationToken cancellationToken)
    {
        await ChooseSourceAsync(
            SoftwarePackageSourceKind.Directory,
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanAddLaunchEntryNow))]
    public void AddLaunchEntry()
    {
        if (!CanAddLaunchEntry)
        {
            return;
        }

        var entry = new SoftwareLaunchEntryEditorViewModel(
            RelativeFiles,
            _executableLaunchFiles,
            _filePathSet,
            _strings,
            RemoveLaunchEntry);
        entry.Changed += OnLaunchEntryChanged;
        LaunchEntries.Add(entry);
        MarkInputChanged();
        OnPropertyChanged(nameof(HasLaunchEntries));
        OnPropertyChanged(nameof(LaunchEntriesEmptyVisibility));
    }

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private async Task SubmitAsync(CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            StatusMessage = _strings.Get(UiTextKey.SoftwareImportBusy);
            return;
        }

        if (NeedsSourceDecision || IsCommitted)
            return;

        await RunTrackedAsync(
            async token =>
            {
                if (_commitOutcomeUnknown)
                {
                    await QueryUnknownOperationForCommandAsync(token);
                    return;
                }

                if (!TryBuildRequest(
                        out SoftwarePackageImportRequest? request,
                        out _))
                {
                    StatusMessage = ValidationMessage;
                    return;
                }

                if (_importOperationId == Guid.Empty)
                {
                    _importOperationId = Guid.NewGuid();
                    _operationInputGeneration = _inputGeneration;
                    _hasAttempted = false;
                }
                else if (_operationInputGeneration != _inputGeneration)
                {
                    _importOperationId = Guid.NewGuid();
                    _operationInputGeneration = _inputGeneration;
                    _hasAttempted = false;
                }

                request = request with
                {
                    ImportOperationId = _importOperationId
                };
                WasCancelled = false;
                StatusMessage = _strings.Get(UiTextKey.SoftwareImportBusy);
                NotifyOperationState();
                try
                {
                    if (_operationInputGeneration != _inputGeneration)
                    {
                        return;
                    }

                    if (_hasAttempted)
                    {
                        SoftwareImportReceipt? prior =
                            await GetImportAsync(
                                _importOperationId,
                                token);
                        if (HandleObservedReceipt(prior))
                        {
                            return;
                        }
                    }

                    _hasAttempted = true;
                    SoftwareImportReceipt receipt;
                    await using (IMediaOperationLease? write =
                        _uiWrites?.Begin(token))
                    {
                        receipt = await _import.ImportAsync(request, token);
                    }
                    ApplyCommittedReceipt(receipt, cleanupPending: false);
                    if (_commitOutcomeUnknown)
                    {
                        await QueryUnknownOperationForCommandAsync(token);
                    }
                }
                catch (OperationCanceledException)
                    when (token.IsCancellationRequested)
                {
                    if (!_commitOutcomeUnknown)
                    {
                        WasCancelled = true;
                        StatusMessage =
                            _strings.Get(UiTextKey.SoftwareImportCancelled);
                    }
                }
                catch (SoftwareImportException exception)
                {
                    await HandleImportFailureAsync(exception, token);
                }
                catch (MediaOperationRejectedException)
                {
                    StatusMessage = _strings.Get(
                        UiTextKey.SoftwareImportShuttingDown);
                }
                catch (Exception exception)
                {
                    _logger?.LogError(
                        exception,
                        "SoftwareImportUnexpectedFailure");
                    _commitOutcomeUnknown = true;
                    _lastErrorCode = "software.import.unknown";
                    StatusMessage = FormatImportFailure(
                        _strings.Get(UiTextKey.SoftwareImportUnknown),
                        "software.import.unknown",
                        SoftwareImportPhase.ReadOperation);
                    NotifyOperationState();
                    await QueryUnknownOperationForCommandAsync(token);
                }
            },
            cancellationToken);
    }

    private bool CanSubmit() =>
        !IsBusy
        && !NeedsSourceDecision
        && _preview is not null
        && (IsCommitted
            ? false
            : _commitOutcomeUnknown || IsCurrentManifestValid());

    private bool CanChooseSourceNow() => CanChooseSource;

    private bool CanAddLaunchEntryNow() => CanAddLaunchEntry;

    private async Task ChooseSourceAsync(
        SoftwarePackageSourceKind kind,
        CancellationToken cancellationToken)
    {
        if (!CanChangeDraft || _replacement is not null)
            return;

        await RunTrackedAsync(
            async token =>
            {
                WasCancelled = false;
                long generation = Volatile.Read(ref _inputGeneration);
                StatusMessage = _strings.Get(
                    UiTextKey.SoftwareImportPreviewLoading);
                try
                {
                    string? path = kind
                        == SoftwarePackageSourceKind.ZipArchive
                        ? await _filePicker.PickFileAsync(
                            _strings.Get(
                                UiTextKey.SoftwareImportChooseZipPickerTitle),
                            [".zip"],
                            token)
                        : await _folderPicker.PickFolderAsync(
                            _strings.Get(
                                UiTextKey.SoftwareImportChooseFolderPickerTitle),
                            token);
                    if (!IsCurrent(generation, token))
                    {
                        return;
                    }
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        ShowPickerCancellation();
                        return;
                    }

                    SoftwarePackagePreview preview =
                        await _inspector.InspectAsync(
                            new SoftwarePreviewRequest(path, kind),
                            token);
                    if (!IsCurrent(generation, token))
                    {
                        return;
                    }

                    if (preview.SourceKind != kind
                        || !StringComparer.Ordinal.Equals(
                            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),
                            preview.SourceFullPath))
                    {
                        throw new SoftwarePreviewException(SoftwarePreviewErrorCode.SourceChanged);
                    }

                    PreparedSource next = PrepareSource(preview);
                    if (!IsCurrent(generation, token))
                        return;

                    if (_preview is { } current
                        && (HasLaunchEntries || !StringComparer.Ordinal.Equals(
                            DisplayName, SuggestedDisplayName(current))))
                    {
                        _replacement = next;
                        _mustConfirmRetainedSource = false;
                        StatusMessage = string.Format(
                            CultureInfo.CurrentCulture,
                            _strings.Get(UiTextKey.SoftwareImportReviewReplacementFormat),
                            next.SourceText, next.CountsText, next.BytesText);
                        NotifyOperationState();
                        return;
                    }

                    ApplyPreview(next);
                }
                catch (Exception) when (token.IsCancellationRequested)
                {
                    ShowPickerCancellation();
                }
                catch (SoftwarePreviewException exception)
                {
                    _logger?.LogError(
                        exception,
                        "SoftwareImportPreviewFailed");
                    ShowSourceFailure(FormatPreviewFailure(exception));
                }
                catch (Exception exception)
                {
                    _logger?.LogError(
                        exception,
                        "SoftwareImportPickerOrPreviewFailed");
                    ShowSourceFailure(string.Format(
                        CultureInfo.CurrentCulture,
                        _strings.Get(UiTextKey.SoftwareImportPreviewFailedFormat),
                        "software.preview.unknown"));
                }
            },
            cancellationToken);
    }

    private void ShowPickerCancellation()
    {
        StatusMessage = _strings.Get(_preview is null
            ? UiTextKey.SoftwareImportCancelled
            : _mustConfirmRetainedSource
                ? UiTextKey.SoftwareImportConfirmRetained
                : UiTextKey.SoftwareImportDraftRetained);
    }

    private void ShowSourceFailure(string message)
    {
        if (_preview is not null)
        {
            _replacement = null;
            _mustConfirmRetainedSource = true;
            message += Environment.NewLine + _strings.Get(UiTextKey.SoftwareImportConfirmRetained);
        }
        StatusMessage = message;
        NotifyOperationState();
    }

    private sealed record PreparedSource(
        SoftwarePackagePreview Preview,
        IReadOnlyList<SoftwareImportTreeNodeViewModel> Tree,
        IReadOnlyList<string> Files,
        IReadOnlyList<string> Executables,
        IReadOnlyList<string> Directories,
        string Name,
        string SourceText,
        string CountsText,
        string BytesText,
        string InventoryText);

    private PreparedSource PrepareSource(SoftwarePackagePreview preview)
    {
        // Finish all fallible validation and projection before releasing the old draft.
        SoftwareTargetPayload target = SoftwareTargetPayloadPlanner.Create(
            preview, new SoftwarePreviewLimits());
        var files = Array.AsReadOnly(preview.Entries
            .Where(entry => entry.Kind == SoftwareEntryKind.File)
            .Select(entry => entry.RelativePath)
            .ToArray());
        return new PreparedSource(
            preview,
            BuildInventoryTree(target.Entries),
            files,
            Array.AsReadOnly(files
                .Where(SoftwareLaunchEntryEditorViewModel.IsExecutableFileCandidate)
                .ToArray()),
            Array.AsReadOnly(target.Entries
                .Where(entry => entry.Kind == SoftwareEntryKind.Directory)
                .Select(entry => entry.RelativePath)
                .ToArray()),
            SuggestedDisplayName(preview),
            string.Format(CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SoftwareImportPreviewSourceFormat),
                SourceKindLabel(preview.SourceKind), preview.SourceFullPath),
            string.Format(CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SoftwareImportPreviewCountsFormat),
                preview.FileCount, preview.DirectoryCount),
            string.Format(CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SoftwareImportPreviewBytesFormat),
                preview.TotalFileBytes),
            string.Format(CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SoftwareImportPreviewInventoryShaFormat),
                preview.InventorySha256));
    }

    private void ApplyPreview(PreparedSource next)
    {
        Interlocked.Increment(ref _inputGeneration);
        _replacement = null;
        _mustConfirmRetainedSource = false;
        foreach (SoftwareLaunchEntryEditorViewModel entry in LaunchEntries)
            entry.Changed -= OnLaunchEntryChanged;
        LaunchEntries.Clear();
        _importOperationId = Guid.Empty;
        _operationInputGeneration = -1;
        _hasAttempted = false;
        _activeFailure = null;
        _retainedResource = null;
        _lastErrorCode = null;

        _preview = next.Preview;
        Inventory = next.Preview.Entries;
        InventoryTree = next.Tree;
        RelativeFiles = next.Files;
        _executableLaunchFiles = next.Executables;
        _directoryPaths = next.Directories;
        _filePathSet = RelativeFiles.ToHashSet(StringComparer.Ordinal);
        _directoryPathSet = _directoryPaths.ToHashSet(StringComparer.Ordinal);
        DisplayName = next.Name;
        PreviewSourceText = next.SourceText;
        PreviewCountsText = next.CountsText;
        PreviewBytesText = next.BytesText;
        PreviewInventoryText = next.InventoryText;
        OnPropertyChanged(nameof(Inventory));
        OnPropertyChanged(nameof(InventoryTree));
        OnPropertyChanged(nameof(RelativeFiles));
        OnPropertyChanged(nameof(Preview));
        OnPropertyChanged(nameof(HasPreview));
        ValidateInputs();
        StatusMessage = _strings.Get(UiTextKey.SoftwareImportPreviewReady);
        NotifyOperationState();
    }

    private static IReadOnlyList<SoftwareImportTreeNodeViewModel>
        BuildInventoryTree(
            IReadOnlyList<SoftwareTargetPayloadEntry> entries)
    {
        var root = new InventoryTreeBuilder(string.Empty, string.Empty);
        foreach (SoftwareTargetPayloadEntry entry in entries)
        {
            string[] parts = entry.RelativePath.Split('/');
            InventoryTreeBuilder current = root;
            string relative = string.Empty;
            for (int index = 0; index < parts.Length; index++)
            {
                relative = relative.Length == 0
                    ? parts[index]
                    : relative + "/" + parts[index];
                bool last = index == parts.Length - 1;
                bool directory = !last
                    || entry.Kind == SoftwareEntryKind.Directory;
                current = current.GetOrAdd(parts[index], relative, directory);
            }
        }

        return root.BuildChildren(depth: 0);
    }

    private void MarkInputChanged()
    {
        if (!CanEdit)
            return;

        Interlocked.Increment(ref _inputGeneration);
        if (_importOperationId != Guid.Empty)
        {
            _importOperationId = Guid.Empty;
            _operationInputGeneration = -1;
            _hasAttempted = false;
            _activeFailure = null;
            _retainedResource = null;
            _lastErrorCode = null;
        }
        ValidateInputs();
        NotifyOperationState();
    }

    private bool IsCurrent(long generation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return generation == Volatile.Read(ref _inputGeneration);
    }

    private bool IsCurrentManifestValid() =>
        TryBuildRequest(out _, out _);

    private bool TryBuildRequest(
        [NotNullWhen(true)] out SoftwarePackageImportRequest? request,
        out string validation)
    {
        request = null;
        validation = string.Empty;
        if (_preview is not { } preview)
        {
            validation =
                _strings.Get(UiTextKey.SoftwareImportChooseSourcePrompt);
            return false;
        }

        string displayName = DisplayName.Trim();
        if (string.IsNullOrWhiteSpace(displayName)
            || displayName.Length > 256
            || displayName.Any(char.IsControl))
        {
            validation =
                _strings.Get(UiTextKey.SoftwareImportValidationDisplayName);
            return false;
        }
        if (LaunchEntries.Count > 32)
        {
            validation =
                _strings.Get(UiTextKey.SoftwareImportValidationTooMany);
            return false;
        }

        var launches = new List<SoftwareLaunchEntry>(
            LaunchEntries.Count);
        foreach (SoftwareLaunchEntryEditorViewModel row in LaunchEntries)
        {
            if (!_filePathSet.Contains(row.RelativeFile))
            {
                validation = _strings.Get(
                    UiTextKey.SoftwareImportValidationLaunchFile);
                return false;
            }
            if (row.RelativeWorkingDirectory.Length != 0
                && !_directoryPathSet.Contains(
                    row.RelativeWorkingDirectory))
            {
                validation = _strings.Get(
                    UiTextKey.SoftwareImportValidationWorkingDirectory);
                return false;
            }
            if (!row.TryBuildArguments(
                    out IReadOnlyList<string> arguments))
            {
                validation = _strings.Get(
                    UiTextKey.SoftwareImportValidationArguments);
                return false;
            }
            launches.Add(new(
                row.RelativeFile,
                arguments,
                row.RelativeWorkingDirectory));
        }

        Guid operationId = _importOperationId;
        if (operationId == Guid.Empty)
        {
            operationId = Guid.NewGuid();
        }
        request = new SoftwarePackageImportRequest(
            operationId,
            preview,
            displayName,
            Array.AsReadOnly(launches.ToArray()));
        return true;
    }

    private async Task HandleImportFailureAsync(
        SoftwareImportException exception,
        CancellationToken cancellationToken)
    {
        _activeFailure = exception;
        _lastErrorCode = exception.Code;
        _retainedResource = exception.RetainedResource
            ?? _retainedResource;
        _logger?.LogError(
            exception,
            "SoftwareImportFailed Code={Code} Phase={Phase} CommitKnowledge={CommitKnowledge}",
            exception.Code,
            exception.Phase,
            exception.CommitKnowledge);

        if (TryGetConfirmedCommittedOperation(
                exception,
                out SoftwareImportReceipt? operation))
        {
            ApplyCommittedReceipt(
                operation,
                cleanupPending:
                    exception.CommitKnowledge
                        != SoftwareImportCommitKnowledge.Confirmed
                    || exception.CleanupFailures.Count != 0
                    || exception.RetainedResource is not null);
            if (_commitOutcomeUnknown)
            {
                await QueryUnknownOperationForCommandAsync(
                    cancellationToken);
            }
            return;
        }

        if (exception.CommitKnowledge
                == SoftwareImportCommitKnowledge.Unknown
            || (exception.Operation?.State
                    == SoftwareImportState.Committed
                && exception.CommitKnowledge
                    != SoftwareImportCommitKnowledge.Confirmed)
            || exception.RetainedResource is not null
            || exception.Code is SoftwareImportCode.CleanupUnknown
                or SoftwareImportCode.RecoveryRequired)
        {
            _commitOutcomeUnknown = true;
            StatusMessage = FormatImportFailure(
                _strings.Get(
                    exception.Code == SoftwareImportCode.RecoveryRequired
                        ? UiTextKey.SoftwareImportRecoveryRequired
                        : UiTextKey.SoftwareImportUnknown),
                exception.Code,
                exception.Phase);
            NotifyOperationState();
            await QueryUnknownOperationForCommandAsync(
                cancellationToken);
            return;
        }

        if (exception.Code == SoftwareImportCode.Cancelled)
        {
            WasCancelled = true;
            StatusMessage =
                _strings.Get(UiTextKey.SoftwareImportCancelled);
            NotifyOperationState();
            return;
        }

        StatusMessage = FormatImportFailure(
            exception.Code == SoftwareImportCode.InvalidRequest
                ? _strings.Get(UiTextKey.SoftwareImportInvalid)
                : exception.Code == SoftwareImportCode.Unsupported
                    ? _strings.Get(UiTextKey.SoftwareImportUnsupported)
                    : _strings.Get(UiTextKey.SoftwareImportFailed),
            exception.Code,
            exception.Phase);
        NotifyOperationState();
    }

    private async Task QueryUnknownOperationForCommandAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            await QueryUnknownOperationAsync(cancellationToken);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested
                && _commitOutcomeUnknown)
        {
            // The import outcome remains Unknown. Cancellation ends this
            // observation only; it is not an import rollback or close ack.
        }
    }

    private async Task QueryUnknownOperationAsync(
        CancellationToken cancellationToken)
    {
        if (_importOperationId == Guid.Empty)
        {
            return;
        }

        try
        {
            SoftwareImportReceipt? observed =
                await GetImportAsync(_importOperationId, cancellationToken);
            if (observed is null)
            {
                StatusMessage = FormatImportFailure(
                    _strings.Get(UiTextKey.SoftwareImportUnknown),
                    "software.import.not_found_after_unknown",
                    SoftwareImportPhase.ReadOperation);
                NotifyOperationState();
                return;
            }

            if (HandleObservedReceipt(observed))
            {
                return;
            }

            StatusMessage = FormatImportFailure(
                _strings.Get(UiTextKey.SoftwareImportRecoveryRequired),
                observed.State.ToString(),
                SoftwareImportPhase.ReadOperation);
            NotifyOperationState();
        }
        catch (SoftwareImportException exception)
        {
            _activeFailure = exception;
            _lastErrorCode = exception.Code;
            _retainedResource = exception.RetainedResource
                ?? _retainedResource;
            if (TryGetConfirmedCommittedOperation(
                    exception,
                    out SoftwareImportReceipt? operation))
            {
                ApplyCommittedReceipt(
                    operation,
                    cleanupPending:
                        exception.CommitKnowledge
                            != SoftwareImportCommitKnowledge.Confirmed
                        || exception.CleanupFailures.Count != 0
                        || exception.RetainedResource is not null);
                return;
            }
            _commitOutcomeUnknown = true;
            StatusMessage = FormatImportFailure(
                _strings.Get(UiTextKey.SoftwareImportUnknown),
                exception.Code,
                exception.Phase);
            NotifyOperationState();
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger?.LogError(
                exception,
                "SoftwareImportUnknownQueryFailed");
            _commitOutcomeUnknown = true;
            StatusMessage = FormatImportFailure(
                _strings.Get(UiTextKey.SoftwareImportUnknown),
                "software.import.query_failed",
                SoftwareImportPhase.ReadOperation);
            NotifyOperationState();
        }
    }

    private async Task<SoftwareImportReceipt?> GetImportAsync(
        Guid importOperationId,
        CancellationToken cancellationToken)
    {
        await using IMediaOperationLease? write =
            _uiWrites?.Begin(cancellationToken);
        return await _import.GetImportAsync(
            importOperationId,
            cancellationToken);
    }

    private bool HandleObservedReceipt(SoftwareImportReceipt? receipt)
    {
        if (receipt is null)
        {
            return false;
        }
        if (receipt.State != SoftwareImportState.Committed)
        {
            return false;
        }

        ApplyCommittedReceipt(
            receipt,
            cleanupPending:
                _cleanupPending
                || _activeFailure?.CleanupFailures.Count > 0
                || _retainedResource is not null);
        return true;
    }

    private void ApplyCommittedReceipt(
        SoftwareImportReceipt receipt,
        bool cleanupPending)
    {
        if (receipt.ImportOperationId != _importOperationId)
        {
            _commitOutcomeUnknown = true;
            _lastErrorCode = SoftwareImportCode.StoreContract;
            StatusMessage = FormatImportFailure(
                _strings.Get(UiTextKey.SoftwareImportFailed),
                "software.import.operation_mismatch",
                SoftwareImportPhase.Commit);
            NotifyOperationState();
            return;
        }

        if (receipt.State != SoftwareImportState.Committed
            || receipt.Package is null
            || receipt.Package.PackageId != receipt.PackageId
            || receipt.Published is null)
        {
            _commitOutcomeUnknown = true;
            StatusMessage = FormatImportFailure(
                _strings.Get(UiTextKey.SoftwareImportUnknown),
                "software.import.incomplete_committed_receipt",
                SoftwareImportPhase.Commit);
            NotifyOperationState();
            return;
        }

        _committedReceipt = receipt;
        _commitOutcomeUnknown = false;
        _cleanupPending = cleanupPending;
        if (!cleanupPending)
        {
            _lastErrorCode = null;
            _activeFailure = null;
            _retainedResource = null;
        }
        StatusMessage = cleanupPending
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SoftwareImportCommittedCleanupFormat),
                receipt.PackageId.ToString("D"))
            : string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SoftwareImportCommittedFormat),
                receipt.PackageId.ToString("D"));
        NotifyOperationState();
    }

    private static bool TryGetConfirmedCommittedOperation(
        SoftwareImportException exception,
        [NotNullWhen(true)] out SoftwareImportReceipt? operation)
    {
        // A committed-shaped receipt is not confirmation when the write
        // acknowledgement itself is Unknown or NotAttempted.
        if (exception.CommitKnowledge
                == SoftwareImportCommitKnowledge.Confirmed
            && exception.Operation
                is { State: SoftwareImportState.Committed } confirmed)
        {
            operation = confirmed;
            return true;
        }

        operation = null;
        return false;
    }

    private string FormatPreviewFailure(SoftwarePreviewException exception)
    {
        string reason = exception.Code switch
        {
            SoftwarePreviewErrorCode.PackageUnsupported
                or SoftwarePreviewErrorCode.MemberPathInvalid
                or SoftwarePreviewErrorCode.MemberAmbiguous
                => _strings.Get(UiTextKey.SoftwareImportUnsupported),
            SoftwarePreviewErrorCode.InvalidRequest
                => _strings.Get(UiTextKey.SoftwareImportInvalid),
            _ => _strings.Get(UiTextKey.SoftwareImportFailed)
        };
        return string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.SoftwareImportPreviewFailedFormat),
            reason + " " + exception.Code);
    }

    private string FormatImportFailure(
        string reason,
        string code,
        SoftwareImportPhase phase) =>
        string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.SoftwareImportImportFailedFormat),
            reason,
            string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SoftwareImportFailureDetailFormat),
                code,
                phase));

    private string FormatImportFailure(
        string reason,
        string state,
        string detail) =>
        string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.SoftwareImportImportFailedFormat),
            reason,
            string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SoftwareImportFailureDetailFormat),
                state,
                detail));

    private string SuggestedDisplayName(SoftwarePackagePreview preview)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(
            preview.SourceFullPath);
        string name = preview.SourceKind
            == SoftwarePackageSourceKind.ZipArchive
            ? Path.GetFileNameWithoutExtension(trimmed)
            : Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name)
            ? _strings.Get(UiTextKey.SoftwareImportDefaultDisplayName)
            : name;
    }

    private string SourceKindLabel(SoftwarePackageSourceKind kind) =>
        _strings.Get(kind switch
        {
            SoftwarePackageSourceKind.ZipArchive =>
                UiTextKey.SoftwareImportSourceKindZip,
            SoftwarePackageSourceKind.Directory =>
                UiTextKey.SoftwareImportSourceKindDirectory,
            _ => UiTextKey.SoftwareImportSourceKindUnknown
        });

    private void RemoveLaunchEntry(
        SoftwareLaunchEntryEditorViewModel entry)
    {
        if (!CanEdit || !LaunchEntries.Remove(entry))
        {
            return;
        }
        entry.Changed -= OnLaunchEntryChanged;
        MarkInputChanged();
        OnPropertyChanged(nameof(HasLaunchEntries));
        OnPropertyChanged(nameof(LaunchEntriesEmptyVisibility));
    }

    private void OnLaunchEntryChanged(object? sender, EventArgs args)
    {
        _ = sender;
        _ = args;
        MarkInputChanged();
    }

    private void ValidateInputs()
    {
        ValidationMessage = TryBuildRequest(out _, out string validation)
            ? string.Empty
            : validation;
        SubmitCommand.NotifyCanExecuteChanged();
        AddLaunchEntryCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanAddLaunchEntry));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanChooseSource));
    }

    private async Task RunTrackedAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken)
    {
        TaskCompletionSource<bool> completion;
        lock (_operationSync)
        {
            if (IsBusy)
            {
                return;
            }
            completion = new(
                TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_idleSync)
            {
                _idleCompletion = completion;
            }
            IsBusy = true;
        }

        try
        {
            await operation(cancellationToken);
        }
        finally
        {
            lock (_operationSync)
            {
                IsBusy = false;
            }
            completion.TrySetResult(true);
            lock (_idleSync)
            {
                if (ReferenceEquals(_idleCompletion, completion))
                {
                    _idleCompletion = null;
                }
            }
        }
    }

    private void NotifyOperationState()
    {
        OnPropertyChanged(nameof(IsCommitted));
        OnPropertyChanged(nameof(CommitOutcomeUnknown));
        OnPropertyChanged(nameof(CleanupPending));
        OnPropertyChanged(nameof(BusyVisibility));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanChooseSource));
        OnPropertyChanged(nameof(CanAddLaunchEntry));
        OnPropertyChanged(nameof(HasLaunchEntries));
        OnPropertyChanged(nameof(PreviewVisibility));
        OnPropertyChanged(nameof(LaunchEntriesEmptyVisibility));
        OnPropertyChanged(nameof(PrimaryActionLabel));
        OnPropertyChanged(nameof(SecondaryActionLabel));
        OnPropertyChanged(nameof(OperationIdentityText));
        OnPropertyChanged(nameof(ImportOperationId));
        OnPropertyChanged(nameof(KeepDraftVisibility));
        OnPropertyChanged(nameof(ReplaceDraftVisibility));
        KeepDraftCommand.NotifyCanExecuteChanged();
        ReplaceDraftCommand.NotifyCanExecuteChanged();
        ChooseZipCommand.NotifyCanExecuteChanged();
        ChooseFolderCommand.NotifyCanExecuteChanged();
        AddLaunchEntryCommand.NotifyCanExecuteChanged();
        SubmitCommand.NotifyCanExecuteChanged();
    }

    partial void OnDisplayNameChanged(string value)
    {
        _ = value;
        if (!IsBusy)
        {
            MarkInputChanged();
        }
    }

    partial void OnIsBusyChanged(bool value)
    {
        _ = value;
        NotifyOperationState();
    }
}

/// <summary>
/// One explicit launch configuration row. Arguments are entered one per line and
/// are passed as an ordered array without shell parsing or command execution.
/// </summary>
public sealed class SoftwareLaunchEntryEditorViewModel : ObservableObject
{
    private readonly IReadOnlySet<string> _availableFilePathSet;
    private readonly IReadOnlyList<string> _executableFiles;
    private readonly IUiStringProvider _strings;
    private string _relativeFile = string.Empty;
    private string _argumentsText = string.Empty;
    private string _relativeWorkingDirectory = string.Empty;
    private string _candidateQuery = string.Empty;
    private bool _showAllFiles;
    private string? _candidateSelection;
    private IReadOnlyList<string> _visibleCandidates = [];

    public SoftwareLaunchEntryEditorViewModel(
        IReadOnlyList<string> availableFiles,
        IUiStringProvider strings,
        Action<SoftwareLaunchEntryEditorViewModel> remove)
        : this(
            availableFiles,
            executableFiles: null,
            availableFilePathSet: null,
            strings,
            remove)
    {
    }

    internal SoftwareLaunchEntryEditorViewModel(
        IReadOnlyList<string> availableFiles,
        IReadOnlyList<string>? executableFiles,
        IReadOnlySet<string>? availableFilePathSet,
        IUiStringProvider strings,
        Action<SoftwareLaunchEntryEditorViewModel> remove)
    {
        AvailableFiles = availableFiles
            ?? throw new ArgumentNullException(nameof(availableFiles));
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        ArgumentNullException.ThrowIfNull(remove);
        _executableFiles = executableFiles
            ?? CreateExecutableFiles(AvailableFiles);
        _availableFilePathSet = availableFilePathSet
            ?? AvailableFiles.ToHashSet(StringComparer.Ordinal);
        LaunchFileLabel =
            strings.Get(UiTextKey.SoftwareImportLaunchFileLabel);
        CandidateQueryLabel =
            strings.Get(UiTextKey.SoftwareImportLaunchCandidateSearchLabel);
        CandidateQueryPlaceholder = strings.Get(
            UiTextKey.SoftwareImportLaunchCandidateSearchPlaceholder);
        ClearCandidateQueryLabel = strings.Get(
            UiTextKey.SoftwareImportClearLaunchCandidateSearch);
        ShowAllFilesLabel = strings.Get(
            UiTextKey.SoftwareImportShowAllLaunchCandidates);
        CandidateListLabel = strings.Get(
            UiTextKey.SoftwareImportLaunchCandidateListLabel);
        CandidateSelectLabel = strings.Get(
            UiTextKey.SoftwareImportLaunchCandidateSelect);
        ArgumentsLabel =
            strings.Get(UiTextKey.SoftwareImportArgumentsLabel);
        ArgumentsPlaceholder =
            strings.Get(UiTextKey.SoftwareImportArgumentsPlaceholder);
        WorkingDirectoryLabel =
            strings.Get(UiTextKey.SoftwareImportWorkingDirectoryLabel);
        WorkingDirectoryPlaceholder =
            strings.Get(UiTextKey.SoftwareImportWorkingDirectoryPlaceholder);
        RemoveLabel =
            strings.Get(UiTextKey.SoftwareImportRemoveLaunchEntry);
        RemoveCommand = new RelayCommand(() => remove(this));
        ClearCandidateQueryCommand =
            new RelayCommand(ClearCandidateQuery);
        SelectCandidateCommand =
            new RelayCommand(SelectCandidate, CanSelectCandidate);
        RefreshVisibleCandidates();
    }

    public IReadOnlyList<string> AvailableFiles { get; }

    public IReadOnlyList<string> VisibleCandidates => _visibleCandidates;

    public int VisibleCandidateCount => _visibleCandidates.Count;

    public IRelayCommand RemoveCommand { get; }

    public IRelayCommand ClearCandidateQueryCommand { get; }

    public IRelayCommand SelectCandidateCommand { get; }

    public string LaunchFileLabel { get; }

    public string CandidateQueryLabel { get; }

    public string CandidateQueryPlaceholder { get; }

    public string ClearCandidateQueryLabel { get; }

    public string ShowAllFilesLabel { get; }

    public string CandidateListLabel { get; }

    public string CandidateSelectLabel { get; }

    public string ArgumentsLabel { get; }

    public string ArgumentsPlaceholder { get; }

    public string WorkingDirectoryLabel { get; }

    public string WorkingDirectoryPlaceholder { get; }

    public string RemoveLabel { get; }

    public string CandidateQuery
    {
        get => _candidateQuery;
        set
        {
            if (SetProperty(ref _candidateQuery, value ?? string.Empty))
            {
                RefreshVisibleCandidates();
            }
        }
    }

    public bool ShowAllFiles
    {
        get => _showAllFiles;
        set
        {
            if (SetProperty(ref _showAllFiles, value))
            {
                RefreshVisibleCandidates();
            }
        }
    }

    public string? CandidateSelection
    {
        get => _candidateSelection;
        set
        {
            string? normalized = value is not null
                && _visibleCandidates.Contains(value, StringComparer.Ordinal)
                    ? value
                    : null;
            if (SetProperty(ref _candidateSelection, normalized))
            {
                SelectCandidateCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string SelectedFileSummary => _relativeFile.Length == 0
        ? _strings.Get(UiTextKey.SoftwareImportLaunchNoSelectedFile)
        : string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.SoftwareImportLaunchSelectedFileFormat),
            _relativeFile);

    public string SelectedFileHint
    {
        get
        {
            if (_relativeFile.Length == 0)
            {
                return string.Empty;
            }
            if (!_availableFilePathSet.Contains(_relativeFile))
            {
                return _strings.Get(
                    UiTextKey.SoftwareImportLaunchSelectedFileMissingHint);
            }
            return _strings.Get(IsExecutableFileCandidate(_relativeFile)
                ? UiTextKey.SoftwareImportLaunchSelectedFileExecutableHint
                : UiTextKey.SoftwareImportLaunchSelectedFileNonExecutableHint);
        }
    }

    public Visibility SelectedFileHintVisibility =>
        _relativeFile.Length == 0
            ? Visibility.Collapsed
            : Visibility.Visible;

    public string CandidateCountText => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(UiTextKey.SoftwareImportLaunchCandidateCountFormat),
        _visibleCandidates.Count,
        ShowAllFiles ? AvailableFiles.Count : _executableFiles.Count);

    public string CandidateEmptyText
    {
        get
        {
            if (_visibleCandidates.Count != 0)
            {
                return string.Empty;
            }
            if (AvailableFiles.Count == 0)
            {
                return _strings.Get(
                    UiTextKey.SoftwareImportLaunchCandidateEmptyNoFiles);
            }
            if (!ShowAllFiles && _executableFiles.Count == 0)
            {
                return _strings.Get(
                    UiTextKey.SoftwareImportLaunchCandidateEmptyNoExecutables);
            }
            return _strings.Get(
                UiTextKey.SoftwareImportLaunchCandidateEmptyNoMatches);
        }
    }

    public Visibility CandidateListVisibility =>
        _visibleCandidates.Count == 0
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility CandidateEmptyVisibility =>
        _visibleCandidates.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public event EventHandler? Changed;

    public string RelativeFile
    {
        get => _relativeFile;
        set
        {
            if (SetProperty(ref _relativeFile, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(SelectedFileSummary));
                OnPropertyChanged(nameof(SelectedFileHint));
                OnPropertyChanged(nameof(SelectedFileHintVisibility));
                SelectCandidateCommand.NotifyCanExecuteChanged();
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public string ArgumentsText
    {
        get => _argumentsText;
        set
        {
            if (SetProperty(ref _argumentsText, value ?? string.Empty))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public string RelativeWorkingDirectory
    {
        get => _relativeWorkingDirectory;
        set
        {
            if (SetProperty(
                    ref _relativeWorkingDirectory,
                    value ?? string.Empty))
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    // Keep the file-kind and extension rule aligned with SoftwareLaunchPlanner.
    internal static bool IsExecutableFileCandidate(string relativePath) =>
        StringComparer.OrdinalIgnoreCase.Equals(
            Path.GetExtension(relativePath),
            ".exe");

    private static IReadOnlyList<string> CreateExecutableFiles(
        IReadOnlyList<string> availableFiles) => Array.AsReadOnly(
            availableFiles
                .Where(IsExecutableFileCandidate)
                .ToArray());

    private void ClearCandidateQuery()
    {
        CandidateQuery = string.Empty;
    }

    private bool CanSelectCandidate()
    {
        string? candidate = _candidateSelection;
        return candidate is not null
            && !StringComparer.Ordinal.Equals(candidate, _relativeFile)
            && _visibleCandidates.Contains(candidate, StringComparer.Ordinal);
    }

    private void SelectCandidate()
    {
        string? candidate = _candidateSelection;
        if (candidate is null
            || !_visibleCandidates.Contains(candidate, StringComparer.Ordinal))
        {
            return;
        }
        RelativeFile = candidate;
    }

    private void RefreshVisibleCandidates()
    {
        IReadOnlyList<string> source = ShowAllFiles
            ? AvailableFiles
            : _executableFiles;
        string query = CandidateQuery;
        IReadOnlyList<string> visible;
        if (query.Length == 0)
        {
            visible = source;
        }
        else
        {
            var matches = new List<string>();
            foreach (string relativePath in source)
            {
                if (relativePath.Contains(
                        query,
                        StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(relativePath);
                }
            }
            visible = matches.Count == 0
                ? Array.Empty<string>()
                : Array.AsReadOnly(matches.ToArray());
        }

        _visibleCandidates = visible;
        OnPropertyChanged(nameof(VisibleCandidates));
        OnPropertyChanged(nameof(VisibleCandidateCount));
        OnPropertyChanged(nameof(CandidateCountText));
        OnPropertyChanged(nameof(CandidateEmptyText));
        OnPropertyChanged(nameof(CandidateListVisibility));
        OnPropertyChanged(nameof(CandidateEmptyVisibility));
        if (SetProperty(
                ref _candidateSelection,
                null,
                nameof(CandidateSelection)))
        {
            SelectCandidateCommand.NotifyCanExecuteChanged();
        }
    }

    public bool TryBuildArguments(
        out IReadOnlyList<string> arguments)
    {
        if (ArgumentsText.Length == 0)
        {
            arguments = [];
            return true;
        }

        string normalized = ArgumentsText
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        string[] lines = normalized.Split(
            '\n',
            StringSplitOptions.None);
        if (lines.Length > 32)
        {
            arguments = [];
            return false;
        }

        var values = new string[lines.Length];
        int totalLength = 0;
        for (int index = 0; index < lines.Length; index++)
        {
            string value = lines[index];
            if (value.Length > 2048 || value.Contains('\0'))
            {
                arguments = [];
                return false;
            }
            totalLength = checked(totalLength + value.Length);
            if (totalLength > 8192)
            {
                arguments = [];
                return false;
            }
            values[index] = value;
        }

        arguments = Array.AsReadOnly(values);
        return true;
    }
}

public sealed class SoftwareImportTreeNodeViewModel
{
    internal SoftwareImportTreeNodeViewModel(
        string name,
        string relativePath,
        bool isDirectory,
        bool isExpanded,
        IReadOnlyList<SoftwareImportTreeNodeViewModel> children)
    {
        Name = name;
        RelativePath = relativePath;
        IsDirectory = isDirectory;
        IsExpanded = isExpanded;
        Children = children;
        DisplayName = isDirectory ? name + "/" : name;
    }

    public string Name { get; }

    public string DisplayName { get; }

    public string RelativePath { get; }

    public bool IsDirectory { get; }

    public bool IsExpanded { get; }

    public IReadOnlyList<SoftwareImportTreeNodeViewModel> Children { get; }
}

internal sealed class InventoryTreeBuilder
{
    private readonly Dictionary<string, InventoryTreeBuilder> _children =
        new(StringComparer.Ordinal);

    internal InventoryTreeBuilder(string name, string relativePath)
    {
        Name = name;
        RelativePath = relativePath;
    }

    internal string Name { get; }

    internal string RelativePath { get; }

    internal InventoryTreeBuilder GetOrAdd(
        string name,
        string relativePath,
        bool directory)
    {
        if (!_children.TryGetValue(name, out InventoryTreeBuilder? child))
        {
            child = new InventoryTreeBuilder(name, relativePath);
            _children.Add(name, child);
        }
        if (directory)
        {
            child.IsDirectory = true;
        }
        return child;
    }

    internal bool IsDirectory { get; private set; }

    internal IReadOnlyList<SoftwareImportTreeNodeViewModel>
        BuildChildren(int depth)
    {
        return Array.AsReadOnly(
            _children.Values
                .OrderByDescending(node => node.IsDirectory)
                .ThenBy(node => node.Name, StringComparer.Ordinal)
                .Select(node => new SoftwareImportTreeNodeViewModel(
                    node.Name,
                    node.RelativePath,
                    node.IsDirectory,
                    isExpanded: node.IsDirectory && depth == 0,
                    node.BuildChildren(checked(depth + 1))))
                .ToArray());
    }
}
