using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.StorageUsage;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Pages;

public sealed partial class StorageUsageRowViewModel(
    StorageUsageRole role,
    string? expectedPath,
    string roleText,
    string kindText,
    string statusText,
    string pathText,
    string logicalBytesText,
    string countsText,
    string deltaText,
    string completenessText,
    string? errorCode,
    string accessibleName,
    bool canOpenFolder,
    string openFolderLabel,
    string openFolderAccessibleName,
    ICommand? openFolderCommand) : ObservableObject
{
    private bool _openFolderActionCurrent;

    public StorageUsageRole Role { get; } = role;

    public string? ExpectedPath { get; } = expectedPath;

    public string RoleText { get; } = roleText;

    public string KindText { get; } = kindText;

    public string StatusText { get; } = statusText;

    public string PathText { get; } = pathText;

    public string LogicalBytesText { get; } = logicalBytesText;

    public string CountsText { get; } = countsText;

    public string DeltaText { get; } = deltaText;

    public string CompletenessText { get; } = completenessText;

    public string? ErrorCode { get; } = errorCode;

    public string AccessibleName { get; } = accessibleName;

    public bool CanOpenFolder { get; } = canOpenFolder;

    public string OpenFolderLabel { get; } = openFolderLabel;

    public string OpenFolderAccessibleName { get; } =
        openFolderAccessibleName;

    public ICommand? OpenFolderCommand { get; } = openFolderCommand;

    public Visibility CompletenessVisibility =>
        string.IsNullOrWhiteSpace(CompletenessText)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility ErrorVisibility =>
        string.IsNullOrWhiteSpace(ErrorCode)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility DeltaVisibility =>
        string.IsNullOrWhiteSpace(DeltaText)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility OpenFolderVisibility =>
        CanOpenFolder && _openFolderActionCurrent
            ? Visibility.Visible
            : Visibility.Collapsed;

    internal void SetOpenFolderActionCurrent(bool current)
    {
        if (_openFolderActionCurrent == current)
            return;
        _openFolderActionCurrent = current;
        OnPropertyChanged(nameof(OpenFolderVisibility));
    }
}

public sealed record StorageUsageVolumeViewModel(
    string Key,
    string DisplayName,
    string StatusText,
    string CapacityText,
    string AvailableText,
    string? ErrorCode,
    string AccessibleName)
{
    public Visibility ErrorVisibility =>
        string.IsNullOrWhiteSpace(ErrorCode)
            ? Visibility.Collapsed
            : Visibility.Visible;
}

public sealed record StorageUsageOverlapViewModel(
    string Text,
    string AccessibleName);

public sealed record StorageUsageIssueViewModel(
    string Code,
    string? RoleText,
    string Text);

public sealed partial class StorageUsageViewModel
    : ObservableObject, IStorageUsagePageShutdown
{
    private readonly IStorageUsageService _storage;
    private readonly IUiStringProvider _strings;
    private readonly IStorageUsageFolderOpener? _folderOpener;
    private readonly object _operationSync = new();
    private CancellationTokenSource? _activeOperation;
    private TaskCompletionSource? _activeCompletion;
    private StorageUsageOperationKind? _activeOperationKind;
    private Task<Exception?>? _closingTask;
    private long _operationGeneration;
    private int _closing;
    private int _pageActive;
    private int _externalActionAllowed = 1;
    private IReadOnlyDictionary<StorageUsageRole, StorageUsageObservation>?
        _previousCompleteObservations;

    public StorageUsageViewModel(
        IStorageUsageService storage,
        IUiStringProvider strings)
        : this(storage, strings, folderOpener: null)
    {
    }

    public StorageUsageViewModel(
        IStorageUsageService storage,
        IUiStringProvider strings,
        IStorageUsageFolderOpener? folderOpener)
    {
        _storage = storage
            ?? throw new ArgumentNullException(nameof(storage));
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        _folderOpener = folderOpener;

        Heading = strings.Get(UiTextKey.StorageUsageHeading);
        Description = strings.Get(UiTextKey.StorageUsageDescription);
        RefreshLabel = strings.Get(UiTextKey.StorageUsageRefresh);
        EmptyRowsText = strings.Get(UiTextKey.StorageUsageEmptyRows);
        VolumesHeading = strings.Get(UiTextKey.StorageUsageVolumesHeading);
        OverlapsHeading = strings.Get(UiTextKey.StorageUsageOverlapsHeading);
        IssuesHeading = strings.Get(UiTextKey.StorageUsageIssuesHeading);
        StatusMessage = strings.Get(UiTextKey.StorageUsagePrompt);
    }

    public ObservableCollection<StorageUsageRowViewModel> Rows { get; } = [];

    public ObservableCollection<StorageUsageVolumeViewModel> Volumes
    {
        get;
    } = [];

    public ObservableCollection<StorageUsageOverlapViewModel> Overlaps
    {
        get;
    } = [];

    public ObservableCollection<StorageUsageIssueViewModel> Issues
    {
        get;
    } = [];

    public string Heading { get; }

    public string Description { get; }

    public string RefreshLabel { get; }

    public string EmptyRowsText { get; }

    public string VolumesHeading { get; }

    public string OverlapsHeading { get; }

    public string IssuesHeading { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusVisibility))]
    public partial string StatusMessage { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowsVisibility))]
    [NotifyPropertyChangedFor(nameof(EmptyRowsVisibility))]
    public partial bool HasSnapshot { get; private set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    public bool CanRefresh =>
        !IsBusy && Volatile.Read(ref _closing) == 0;

    public void ActivatePage()
    {
        Interlocked.Exchange(ref _pageActive, 1);
        SetOpenFolderActionsCurrent();
        OpenFolderCommand.NotifyCanExecuteChanged();
    }

    public void DeactivatePage()
    {
        Interlocked.Exchange(ref _pageActive, 0);
        SetOpenFolderActionsCurrent();
        OpenFolderCommand.NotifyCanExecuteChanged();
    }

    public Task<Exception?> SetExternalActionGateAsync(bool allowed)
    {
        Interlocked.Exchange(
            ref _externalActionAllowed,
            allowed ? 1 : 0);
        SetOpenFolderActionsCurrent();
        OpenFolderCommand.NotifyCanExecuteChanged();
        CancellationTokenSource? active;
        Task completion;
        lock (_operationSync)
        {
            if (allowed
                || _activeOperationKind
                    != StorageUsageOperationKind.OpenFolder
                || _activeOperation is null)
            {
                return Task.FromResult<Exception?>(null);
            }
            active = _activeOperation;
            completion = _activeCompletion?.Task ?? Task.CompletedTask;
        }

        Exception? failure = CancelOperation(active);
        return AwaitCancellationAsync(completion, failure);
    }

    public Visibility StatusVisibility =>
        string.IsNullOrWhiteSpace(StatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility RowsVisibility =>
        HasSnapshot && Rows.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility EmptyRowsVisibility =>
        HasSnapshot && Rows.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility VolumesVisibility =>
        HasSnapshot && Volumes.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility OverlapsVisibility =>
        HasSnapshot && Overlaps.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility IssuesVisibility =>
        HasSnapshot && Issues.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        (long Generation, CancellationTokenSource Operation)? started =
            TryBeginOperation(
                cancellationToken,
                StorageUsageOperationKind.Refresh);
        if (started is null)
            return;
        (long generation, CancellationTokenSource operation) = started.Value;
        try
        {
            StatusMessage = _strings.Get(UiTextKey.StorageUsageLoading);
            StorageUsageSnapshot snapshot =
                await _storage.RefreshAsync(operation.Token);
            if (!IsCurrent(generation)
                || operation.IsCancellationRequested)
            {
                return;
            }

            ApplySnapshot(snapshot);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (!IsCurrent(generation))
                return;
            ClearSnapshot();
            StatusMessage = _strings.Get(UiTextKey.StorageUsageFailed);
        }
        finally
        {
            CompleteOperation(generation, operation);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenFolder))]
    private async Task OpenFolderAsync(
        StorageUsageRowViewModel? row,
        CancellationToken cancellationToken)
    {
        if (!CanOpenFolder(row)
            || row is null
            || _folderOpener is null)
        {
            return;
        }

        (long Generation, CancellationTokenSource Operation)? started =
            TryBeginOperation(
                cancellationToken,
                StorageUsageOperationKind.OpenFolder);
        if (started is null)
            return;
        (long generation, CancellationTokenSource operation) = started.Value;
        try
        {
            StorageUsageFolderOpenResult result =
                await _folderOpener.OpenAsync(
                    row.Role,
                    row.ExpectedPath!,
                    operation.Token);
            if (!IsCurrent(generation)
                || operation.IsCancellationRequested)
            {
                return;
            }

            StatusMessage = result.Outcome switch
            {
                StorageUsageFolderOpenOutcome.Opened => string.Empty,
                StorageUsageFolderOpenOutcome.Failed =>
                    _strings.Get(
                        UiTextKey.StorageUsageOpenFolderFailed),
                _ => _strings.Get(
                    UiTextKey.StorageUsageOpenFolderUnavailable)
            };
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsCurrent(generation)
                && !operation.IsCancellationRequested)
            {
                StatusMessage = _strings.Get(
                    UiTextKey.StorageUsageOpenFolderFailed);
            }
        }
        finally
        {
            CompleteOperation(generation, operation);
        }
    }

    private bool CanOpenFolder(StorageUsageRowViewModel? row) =>
        row is not null
        && row.CanOpenFolder
        && Rows.Any(candidate => ReferenceEquals(candidate, row))
        && Volatile.Read(ref _pageActive) != 0
        && Volatile.Read(ref _externalActionAllowed) != 0
        && _folderOpener is not null
        && !IsBusy
        && Volatile.Read(ref _closing) == 0;

    public Task<Exception?> CancelPendingOperationAsync()
    {
        CancellationTokenSource? active;
        StorageUsageOperationKind? activeKind;
        Task completion;
        lock (_operationSync)
        {
            if (_closing != 0)
            {
                return _closingTask
                    ?? Task.FromResult<Exception?>(null);
            }
            _operationGeneration++;
            active = _activeOperation;
            activeKind = _activeOperationKind;
            completion = _activeCompletion?.Task ?? Task.CompletedTask;
        }
        if (active is null)
            return Task.FromResult<Exception?>(null);

        Exception? failure = CancelOperation(active);
        StatusMessage = activeKind
            == StorageUsageOperationKind.OpenFolder
                ? string.Empty
                : failure is null
                    ? _strings.Get(
                        UiTextKey.StorageUsageRefreshCanceled)
                    : _strings.Get(
                        UiTextKey.StorageUsageCancellationFailed);
        RefreshCommand.NotifyCanExecuteChanged();
        OpenFolderCommand.NotifyCanExecuteChanged();
        return AwaitCancellationAsync(completion, failure);
    }

    public Task<Exception?> CloseForShutdownAsync()
    {
        Task completion;
        CancellationTokenSource? active;
        TaskCompletionSource<Exception?> closingCompletion;
        Task<Exception?> closingTask;
        lock (_operationSync)
        {
            if (_closingTask is not null)
                return _closingTask;
            closingCompletion = new TaskCompletionSource<Exception?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            closingTask = closingCompletion.Task;
            _closingTask = closingTask;
            Volatile.Write(ref _closing, 1);
            completion = _activeCompletion?.Task ?? Task.CompletedTask;
            active = _activeOperation;
        }

        _ = CloseForShutdownCoreAsync(
            active,
            completion,
            closingCompletion);
        return closingTask;
    }

    private async Task CloseForShutdownCoreAsync(
        CancellationTokenSource? active,
        Task completion,
        TaskCompletionSource<Exception?> closingCompletion)
    {
        try
        {
            Exception? failure = CancelOperation(active);
            StatusMessage = _strings.Get(UiTextKey.StorageUsageClosing);
            RefreshCommand.NotifyCanExecuteChanged();
            OpenFolderCommand.NotifyCanExecuteChanged();
            await completion;
            closingCompletion.TrySetResult(failure);
        }
        catch (Exception exception)
        {
            closingCompletion.TrySetException(exception);
        }
    }

    private void ApplySnapshot(StorageUsageSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        IReadOnlyDictionary<StorageUsageRole, long> deltas =
            CalculateDeltas(_previousCompleteObservations, snapshot);
        Rows.Clear();
        Volumes.Clear();
        Overlaps.Clear();
        Issues.Clear();

        foreach (StorageUsageObservation observation in snapshot.Observations)
        {
            long? delta = deltas.TryGetValue(
                observation.Role,
                out long bytes)
                ? bytes
                : null;
            Rows.Add(ProjectObservation(observation, delta));
        }
        foreach (StorageUsageVolume volume in snapshot.Volumes)
            Volumes.Add(ProjectVolume(volume));
        foreach (StorageUsageOverlap overlap in snapshot.Overlaps)
            Overlaps.Add(ProjectOverlap(overlap));
        foreach (StorageUsageIssue issue in snapshot.Issues)
            Issues.Add(ProjectIssue(issue));

        StatusMessage = snapshot.Status switch
        {
            StorageUsageSnapshotStatus.Complete =>
                _strings.Get(UiTextKey.StorageUsageComplete),
            StorageUsageSnapshotStatus.Partial =>
                _strings.Get(UiTextKey.StorageUsagePartial),
            _ => _strings.Get(UiTextKey.StorageUsageFailed)
        };
        HasSnapshot = true;
        UpdateDeltaBaseline(snapshot);
        SetOpenFolderActionsCurrent();
        NotifyCollectionVisibility();
        OpenFolderCommand.NotifyCanExecuteChanged();
    }

    private StorageUsageRowViewModel ProjectObservation(
        StorageUsageObservation observation,
        long? deltaBytes)
    {
        string roleText = RoleText(observation.Role);
        string kindText = KindText(
            observation.Role is StorageUsageRole.Database
                or StorageUsageRole.DatabaseWal
                or StorageUsageRole.DatabaseShm
                ? StorageUsageTargetKind.File
                : StorageUsageTargetKind.Directory);
        string statusText = StatusText(observation.Status);
        string pathText = string.IsNullOrWhiteSpace(observation.DisplayPath)
            ? _strings.Get(UiTextKey.StorageUsagePathUnknown)
            : string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.StorageUsagePathFormat),
                observation.DisplayPath);
        string logicalBytesText = observation.LogicalBytes is long bytes
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.StorageUsageLogicalBytesFormat),
                bytes)
            : _strings.Get(UiTextKey.StorageUsageLogicalBytesUnknown);
        string countsText = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.StorageUsageCountsFormat),
            observation.FileCount?.ToString(CultureInfo.CurrentCulture)
                ?? _strings.Get(UiTextKey.StorageUsageUnknownValue),
            observation.DirectoryCount?.ToString(
                CultureInfo.CurrentCulture)
                ?? _strings.Get(UiTextKey.StorageUsageUnknownValue));
        string deltaText = deltaBytes is long delta
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.StorageUsageDeltaFormat),
                FormatSignedBytes(delta))
            : string.Empty;
        string completenessText = CompletenessText(observation);
        string accessibleName = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.StorageUsageRowAccessibleNameFormat),
            roleText,
            statusText,
            pathText,
            logicalBytesText,
            countsText);
        if (!string.IsNullOrEmpty(deltaText))
            accessibleName += "; " + deltaText;
        bool canOpenFolder = CanOpenDirectory(observation);
        string openFolderLabel = canOpenFolder
            ? _strings.Get(UiTextKey.StorageUsageOpenFolder)
            : string.Empty;
        string openFolderAccessibleName = canOpenFolder
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.StorageUsageOpenFolderAccessibleNameFormat),
                roleText)
            : string.Empty;
        return new(
            observation.Role,
            canOpenFolder ? observation.DisplayPath : null,
            roleText,
            kindText,
            statusText,
            pathText,
            logicalBytesText,
            countsText,
            deltaText,
            completenessText,
            observation.ErrorCode,
            accessibleName,
            canOpenFolder,
            openFolderLabel,
            openFolderAccessibleName,
            canOpenFolder ? OpenFolderCommand : null);
    }

    private StorageUsageVolumeViewModel ProjectVolume(
        StorageUsageVolume volume)
    {
        string displayName = string.IsNullOrWhiteSpace(volume.DisplayName)
            ? _strings.Get(UiTextKey.StorageUsageUnknownValue)
            : volume.DisplayName;
        string statusText = StatusText(volume.Status);
        string capacityText = volume.TotalBytes is long total
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.StorageUsageVolumeCapacityFormat),
                total)
            : _strings.Get(UiTextKey.StorageUsageVolumeUnknown);
        string availableText = volume.AvailableBytes is long available
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.StorageUsageVolumeAvailableFormat),
                available)
            : _strings.Get(UiTextKey.StorageUsageVolumeUnknown);
        string accessibleName = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.StorageUsageVolumeAccessibleNameFormat),
            displayName,
            statusText,
            capacityText,
            availableText);
        return new(
            volume.Key,
            displayName,
            statusText,
            capacityText,
            availableText,
            volume.ErrorCode,
            accessibleName);
    }

    private StorageUsageOverlapViewModel ProjectOverlap(
        StorageUsageOverlap overlap)
    {
        string text = string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.StorageUsageOverlapFormat),
            RoleText(overlap.FirstRole),
            RoleText(overlap.SecondRole),
            OverlapText(overlap.Kind));
        return new(text, text);
    }

    private StorageUsageIssueViewModel ProjectIssue(StorageUsageIssue issue)
    {
        string? roleText = issue.Role is StorageUsageRole role
            ? RoleText(role)
            : null;
        string text = roleText is null
            ? issue.Code
            : string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.StorageUsageIssueFormat),
                issue.Code,
                roleText);
        return new(issue.Code, roleText, text);
    }

    private string CompletenessText(StorageUsageObservation observation)
    {
        var parts = new List<string>(2);
        if (observation.SkippedReparsePoints > 0)
        {
            parts.Add(string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.StorageUsageSkippedLinksFormat),
                observation.SkippedReparsePoints));
        }
        if (observation.LimitsReached
            != StorageUsageLimitsReached.None)
        {
            parts.Add(string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.StorageUsageLimitsFormat),
                LimitText(observation.LimitsReached)));
        }
        return string.Join(" ", parts);
    }

    private string LimitText(StorageUsageLimitsReached limits)
    {
        var labels = new List<string>(4);
        if (limits.HasFlag(StorageUsageLimitsReached.FileCount))
        {
            labels.Add(_strings.Get(
                UiTextKey.StorageUsageLimitFileCount));
        }
        if (limits.HasFlag(StorageUsageLimitsReached.DirectoryCount))
        {
            labels.Add(_strings.Get(
                UiTextKey.StorageUsageLimitDirectoryCount));
        }
        if (limits.HasFlag(StorageUsageLimitsReached.Depth))
        {
            labels.Add(_strings.Get(UiTextKey.StorageUsageLimitDepth));
        }
        if (limits.HasFlag(StorageUsageLimitsReached.Elapsed))
        {
            labels.Add(_strings.Get(UiTextKey.StorageUsageLimitElapsed));
        }
        return string.Join(", ", labels);
    }

    private bool CanOpenDirectory(StorageUsageObservation observation) =>
        _folderOpener is not null
        && observation.Role is (
            StorageUsageRole.Inbox
            or StorageUsageRole.Library
            or StorageUsageRole.Work
            or StorageUsageRole.Logs
            or StorageUsageRole.Software
            or StorageUsageRole.Cache)
        && observation.Status is (
            StorageUsageStatus.Complete
            or StorageUsageStatus.Partial)
        && observation.DirectoryCount is not null
        && !string.IsNullOrWhiteSpace(observation.DisplayPath);

    private string RoleText(StorageUsageRole role) =>
        _strings.Get(role switch
        {
            StorageUsageRole.Inbox => UiTextKey.StorageUsageRoleInbox,
            StorageUsageRole.Library => UiTextKey.StorageUsageRoleLibrary,
            StorageUsageRole.Work => UiTextKey.StorageUsageRoleWork,
            StorageUsageRole.Logs => UiTextKey.StorageUsageRoleLogs,
            StorageUsageRole.Software => UiTextKey.StorageUsageRoleSoftware,
            StorageUsageRole.Cache => UiTextKey.StorageUsageRoleCache,
            StorageUsageRole.Database => UiTextKey.StorageUsageRoleDatabase,
            StorageUsageRole.DatabaseWal =>
                UiTextKey.StorageUsageRoleDatabaseWal,
            StorageUsageRole.DatabaseShm =>
                UiTextKey.StorageUsageRoleDatabaseShm,
            _ => UiTextKey.StorageUsageUnknownValue
        });

    private string KindText(StorageUsageTargetKind kind) =>
        _strings.Get(kind switch
        {
            StorageUsageTargetKind.Directory =>
                UiTextKey.StorageUsageKindDirectory,
            _ => UiTextKey.StorageUsageKindFile
        });

    private string StatusText(StorageUsageStatus status) =>
        _strings.Get(status switch
        {
            StorageUsageStatus.Complete =>
                UiTextKey.StorageUsageStatusComplete,
            StorageUsageStatus.Partial =>
                UiTextKey.StorageUsageStatusPartial,
            StorageUsageStatus.Missing =>
                UiTextKey.StorageUsageStatusMissing,
            StorageUsageStatus.Unreadable =>
                UiTextKey.StorageUsageStatusUnreadable,
            StorageUsageStatus.NotConfigured =>
                UiTextKey.StorageUsageStatusNotConfigured,
            _ => UiTextKey.StorageUsageStatusUnknown
        });

    private string OverlapText(StorageUsageOverlapKind kind) =>
        _strings.Get(kind switch
        {
            StorageUsageOverlapKind.SameTarget =>
                UiTextKey.StorageUsageOverlapSameTarget,
            StorageUsageOverlapKind.FirstContainsSecond =>
                UiTextKey.StorageUsageOverlapFirstContainsSecond,
            StorageUsageOverlapKind.SecondContainsFirst =>
                UiTextKey.StorageUsageOverlapSecondContainsFirst,
            _ => UiTextKey.StorageUsageOverlapUnknown
        });

    private void SetOpenFolderActionsCurrent()
    {
        bool current = Volatile.Read(ref _pageActive) != 0
            && Volatile.Read(ref _externalActionAllowed) != 0;
        foreach (StorageUsageRowViewModel row in Rows)
            row.SetOpenFolderActionCurrent(current);
    }

    private void ClearSnapshot()
    {
        Rows.Clear();
        Volumes.Clear();
        Overlaps.Clear();
        Issues.Clear();
        _previousCompleteObservations = null;
        HasSnapshot = false;
        NotifyCollectionVisibility();
        OpenFolderCommand.NotifyCanExecuteChanged();
    }

    private (long Generation, CancellationTokenSource Operation)?
        TryBeginOperation(
            CancellationToken cancellationToken,
            StorageUsageOperationKind kind)
    {
        CancellationTokenSource operation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_operationSync)
        {
            if (_closing != 0 || _activeOperation is not null)
            {
                operation.Dispose();
                return null;
            }
            long generation = ++_operationGeneration;
            _activeOperation = operation;
            _activeCompletion = completion;
            _activeOperationKind = kind;
            IsBusy = true;
            RefreshCommand.NotifyCanExecuteChanged();
            OpenFolderCommand.NotifyCanExecuteChanged();
            return (generation, operation);
        }
    }

    private bool IsCurrent(long generation)
    {
        lock (_operationSync)
            return _closing == 0
                && generation == _operationGeneration;
    }

    private static Exception? CancelOperation(
        CancellationTokenSource? active)
    {
        if (active is null)
            return null;

        try
        {
            active.Cancel();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private static async Task<Exception?> AwaitCancellationAsync(
        Task completion,
        Exception? cancellationFailure)
    {
        await completion;
        return cancellationFailure;
    }

    private void CompleteOperation(
        long generation,
        CancellationTokenSource operation)
    {
        bool completedActive;
        TaskCompletionSource? completed;
        lock (_operationSync)
        {
            completedActive =
                ReferenceEquals(_activeOperation, operation);
            if (completedActive)
            {
                _activeOperation = null;
                _activeOperationKind = null;
                completed = _activeCompletion;
                _activeCompletion = null;
            }
            else
            {
                completed = null;
            }
        }
        operation.Dispose();
        if (completedActive || generation == Volatile.Read(
            ref _operationGeneration))
        {
            IsBusy = false;
            RefreshCommand.NotifyCanExecuteChanged();
            OpenFolderCommand.NotifyCanExecuteChanged();
        }
        completed?.TrySetResult();
    }

    private enum StorageUsageOperationKind
    {
        Refresh,
        OpenFolder
    }

    private void NotifyCollectionVisibility()
    {
        OnPropertyChanged(nameof(RowsVisibility));
        OnPropertyChanged(nameof(EmptyRowsVisibility));
        OnPropertyChanged(nameof(VolumesVisibility));
        OnPropertyChanged(nameof(OverlapsVisibility));
        OnPropertyChanged(nameof(IssuesVisibility));
    }

    private static IReadOnlyDictionary<StorageUsageRole, long>
        CalculateDeltas(
            IReadOnlyDictionary<StorageUsageRole, StorageUsageObservation>?
                previous,
            StorageUsageSnapshot current)
    {
        if (previous is null
            || current.Status == StorageUsageSnapshotStatus.Failed)
        {
            return new Dictionary<StorageUsageRole, long>();
        }

        var deltas = new Dictionary<StorageUsageRole, long>();
        foreach (StorageUsageObservation observation in current.Observations)
        {
            if (!previous.TryGetValue(
                    observation.Role,
                    out StorageUsageObservation? prior)
                || prior.Status != StorageUsageStatus.Complete
                || observation.Status != StorageUsageStatus.Complete
                || prior.LogicalBytes is not long priorBytes
                || observation.LogicalBytes is not long currentBytes
                || string.IsNullOrWhiteSpace(prior.TargetKey)
                || string.IsNullOrWhiteSpace(observation.TargetKey)
                || !StringComparer.Ordinal.Equals(
                    prior.TargetKey,
                    observation.TargetKey)
                || !StringComparer.Ordinal.Equals(
                    prior.VolumeKey,
                    observation.VolumeKey))
            {
                continue;
            }

            deltas.Add(observation.Role, currentBytes - priorBytes);
        }
        return deltas;
    }

    private void UpdateDeltaBaseline(StorageUsageSnapshot snapshot)
    {
        if (snapshot.Status == StorageUsageSnapshotStatus.Failed)
        {
            _previousCompleteObservations = null;
            return;
        }

        _previousCompleteObservations = snapshot.Observations
            .Where(observation =>
                observation.Status == StorageUsageStatus.Complete
                && !string.IsNullOrWhiteSpace(observation.TargetKey)
                && observation.LogicalBytes is not null)
            .ToDictionary(observation => observation.Role);
    }

    private static string FormatSignedBytes(long delta)
    {
        string value = delta.ToString(
            "N0",
            CultureInfo.CurrentCulture);
        return delta > 0 ? "+" + value : value;
    }
}
