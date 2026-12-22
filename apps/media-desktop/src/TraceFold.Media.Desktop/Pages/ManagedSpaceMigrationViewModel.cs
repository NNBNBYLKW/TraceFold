using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Pages;

public interface IManagedSpaceMigrationReviewPrompt
{
    Task<bool> ConfirmMaintenanceBeginAsync(
        CancellationToken cancellationToken);

    Task<ManagedSpaceMigrationDecision> ReviewAsync(
        ManagedSpaceMigrationReview review,
        CancellationToken cancellationToken);

    Task<bool> ConfirmSourceReopenAsync(
        ManagedSpaceMigrationReview review,
        ManagedSpaceMigrationReceipt receipt,
        CancellationToken cancellationToken);
}

public sealed class ManagedSpaceMigrationPreflightDeclinedException(
    string message) : InvalidOperationException(message);

public sealed partial class ManagedSpaceMigrationViewModel
    : ObservableObject
{
    private readonly IDesktopManagedSpaceMigrationController _migration;
    private readonly IFolderPicker _folderPicker;
    private readonly IUiStringProvider _strings;
    private readonly object _operationSync = new();
    private CancellationTokenSource? _activeOperation;
    private TaskCompletionSource? _activeCompletion;
    private long _operationGeneration;
    private bool _operationRunning;
    private string _destinationParentDirectory = string.Empty;
    private string _directoryName = string.Empty;
    private bool _isBusy;
    private string _statusMessage = string.Empty;
    private string _resultText = string.Empty;
    private Visibility _resultVisibility = Visibility.Collapsed;

    public ManagedSpaceMigrationViewModel(
        IDesktopManagedSpaceMigrationController migration,
        IFolderPicker folderPicker,
        DesktopSpaceIdentity currentSpace,
        IUiStringProvider strings)
    {
        _migration = migration
            ?? throw new ArgumentNullException(nameof(migration));
        _folderPicker = folderPicker
            ?? throw new ArgumentNullException(nameof(folderPicker));
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        ArgumentNullException.ThrowIfNull(currentSpace);

        IsManagedCurrentSpace = currentSpace.ManagedContext is not null;
        Heading = strings.Get(UiTextKey.ManagedMigrationHeading);
        Description = strings.Get(UiTextKey.ManagedMigrationDescription);
        ParentDirectoryLabel =
            strings.Get(UiTextKey.ManagedMigrationParentDirectoryLabel);
        ParentDirectoryAccessibleName =
            strings.Get(UiTextKey.ManagedMigrationParentDirectoryAccessibleName);
        ParentDirectoryPlaceholder =
            strings.Get(UiTextKey.ManagedMigrationParentDirectoryPlaceholder);
        ChooseParentLabel =
            strings.Get(UiTextKey.ManagedMigrationChooseParent);
        DirectoryNameLabel =
            strings.Get(UiTextKey.ManagedMigrationDirectoryNameLabel);
        DirectoryNamePlaceholder =
            strings.Get(UiTextKey.ManagedMigrationDirectoryNamePlaceholder);
        RelocateLabel = strings.Get(UiTextKey.ManagedMigrationRelocate);
        StatusMessage = IsManagedCurrentSpace
            ? strings.Get(UiTextKey.ManagedMigrationPrompt)
            : strings.Get(UiTextKey.ManagedMigrationManagedOnly);
    }

    public string Heading { get; }

    public string Description { get; }

    public string ParentDirectoryLabel { get; }

    public string ParentDirectoryAccessibleName { get; }

    public string ParentDirectoryPlaceholder { get; }

    public string ChooseParentLabel { get; }

    public string DirectoryNameLabel { get; }

    public string DirectoryNamePlaceholder { get; }

    public string RelocateLabel { get; }

    public bool IsManagedCurrentSpace { get; }

    public string DestinationParentDirectory
    {
        get => _destinationParentDirectory;
        set
        {
            if (SetProperty(ref _destinationParentDirectory, value))
                RelocateCommand.NotifyCanExecuteChanged();
        }
    }

    public string DirectoryName
    {
        get => _directoryName;
        set
        {
            if (SetProperty(ref _directoryName, value))
                RelocateCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
                RelocateCommand.NotifyCanExecuteChanged();
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(StatusVisibility));
            }
        }
    }

    public string ResultText
    {
        get => _resultText;
        private set => SetProperty(ref _resultText, value);
    }

    public Visibility ResultVisibility
    {
        get => _resultVisibility;
        private set => SetProperty(ref _resultVisibility, value);
    }

    public Visibility StatusVisibility =>
        string.IsNullOrWhiteSpace(StatusMessage)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public bool CanRelocate =>
        IsManagedCurrentSpace
        && !IsBusy
        && !_operationRunning
        && Path.IsPathFullyQualified(DestinationParentDirectory)
        && !string.IsNullOrWhiteSpace(DirectoryName);

    public ManagedSpaceMigrationReview? LastReview { get; private set; }

    public ManagedSpaceMigrationReceipt? LastReceipt { get; private set; }

    [RelayCommand]
    private async Task ChooseParentAsync(CancellationToken cancellationToken)
    {
        if (!IsManagedCurrentSpace || IsBusy)
            return;
        try
        {
            string? selected = await _folderPicker.PickFolderAsync(
                _strings.Get(UiTextKey.ManagedMigrationChooseParentTitle),
                cancellationToken);
            if (!string.IsNullOrWhiteSpace(selected))
                DestinationParentDirectory = selected;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            StatusMessage =
                _strings.Get(UiTextKey.ManagedMigrationFolderPickFailed);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRelocate))]
    private async Task RelocateAsync(CancellationToken cancellationToken)
    {
        if (!CanRelocate)
            return;

        (long generation, CancellationTokenSource operation) =
            BeginOperation(cancellationToken);
        try
        {
            ResultVisibility = Visibility.Collapsed;
            ResultText = string.Empty;
            LastReview = null;
            LastReceipt = null;
            StatusMessage = _strings.Get(UiTextKey.ManagedMigrationInProgress);
            ManagedSpaceMigrationResult result =
                await _migration.RelocateAsync(
                    new ManagedSpaceMigrationRequest(
                        DestinationParentDirectory.Trim(),
                        DirectoryName.Trim()),
                    operation.Token);
            if (!IsCurrent(generation))
                return;

            LastReview = result.Review;
            LastReceipt = result.Receipt;
            ResultText = ReceiptText(result.Outcome, result.Receipt);
            ResultVisibility = Visibility.Visible;
            StatusMessage = result.Outcome
                == ManagedSpaceMigrationOutcome.Completed
                ? _strings.Get(UiTextKey.ManagedMigrationCompleted)
                : _strings.Get(UiTextKey.ManagedMigrationDeclined);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
            if (IsCurrent(generation))
            {
                StatusMessage =
                    _strings.Get(UiTextKey.ManagedMigrationCancelled);
            }
        }
        catch (ManagedSpaceMigrationServiceException exception)
        {
            if (!IsCurrent(generation))
                return;
            if (exception.Code
                    == ManagedSpaceMigrationErrorCode.Cancelled
                && exception.PrimaryFailure
                    is OperationCanceledException)
            {
                ResultVisibility = Visibility.Collapsed;
                ResultText = string.Empty;
                StatusMessage =
                    _strings.Get(UiTextKey.ManagedMigrationCancelled);
                return;
            }
            LastReceipt = exception.Receipt;
            string? conflict = ConflictText(exception);
            ResultText = conflict ?? FailureText(exception);
            ResultVisibility = Visibility.Visible;
            StatusMessage = conflict
                ?? _strings.Get(UiTextKey.ManagedMigrationFailed);
        }
        catch (ManagedSpaceMigrationPreflightDeclinedException)
        {
            if (IsCurrent(generation))
            {
                StatusMessage =
                    _strings.Get(
                        UiTextKey.ManagedMigrationMaintenanceNotStarted);
            }
        }
        catch (Exception)
        {
            if (IsCurrent(generation))
            {
                StatusMessage =
                    _strings.Get(UiTextKey.ManagedMigrationFailed);
            }
        }
        finally
        {
            CompleteOperation(generation, operation);
        }
    }

    public Task<Exception?> DetachViewAsync()
    {
        lock (_operationSync)
        {
            _operationGeneration++;
            if (_activeOperation is null)
                return Task.FromResult<Exception?>(null);
        }

        // Leaving the page detaches only this view. The App-root controller
        // owns the maintenance operation and its review lifetime.
        StatusMessage = _strings.Get(UiTextKey.ManagedMigrationCancelled);
        IsBusy = false;
        return Task.FromResult<Exception?>(null);
    }

    private string FailureText(ManagedSpaceMigrationServiceException failure)
    {
        var parts = new List<string>
        {
            string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ManagedMigrationFailureFormat),
                failure.Code,
                failure.Phase)
        };
        parts.Add(ReceiptText(null, failure.Receipt));
        if (failure.CleanupFailures.Count > 0)
        {
            parts.Add(string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(
                    UiTextKey.ManagedMigrationCleanupFailureCountFormat),
                failure.CleanupFailures.Count));
        }
        return string.Join(Environment.NewLine, parts);
    }

    private string? ConflictText(
        ManagedSpaceMigrationServiceException failure)
    {
        string? key = failure.Code switch
        {
            ManagedSpaceMigrationErrorCode.MaintenanceInProgress =>
                UiTextKey.ManagedMigrationMaintenanceInProgress,
            ManagedSpaceMigrationErrorCode.OtherWriterPresent =>
                failure.Phase
                    == ManagedSpaceMigrationPhase.ValidateRequest
                    ? UiTextKey.ManagedMigrationOtherWriterPresent
                    : UiTextKey
                        .ManagedMigrationOtherWriterPresentAfterSeal,
            ManagedSpaceMigrationErrorCode.SourceWriterUnavailable =>
                UiTextKey.ManagedMigrationSourceWriterUnavailable,
            ManagedSpaceMigrationErrorCode.PreflightUnavailable =>
                UiTextKey.ManagedMigrationPreflightUnavailable,
            _ => null
        };
        return key is null ? null : _strings.Get(key);
    }

    private string ReceiptText(
        ManagedSpaceMigrationOutcome? outcome,
        ManagedSpaceMigrationReceipt receipt)
    {
        string unknown =
            _strings.Get(UiTextKey.ManagedMigrationUnknownValue);
        var lines = new List<string>();
        if (outcome is ManagedSpaceMigrationOutcome value)
        {
            lines.Add(string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.ManagedMigrationOutcomeFormat),
                OutcomeText(value)));
        }
        lines.Add(string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ManagedMigrationOwnershipFormat),
            OwnershipText(receipt.Ownership)));
        lines.Add(string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ManagedMigrationReceiptPathFormat),
            receipt.SourceContext?.DataRoot.CanonicalPath ?? unknown,
            Environment.NewLine,
            receipt.TargetContext?.DataRoot.CanonicalPath ?? unknown));
        lines.Add(string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ManagedMigrationReceiptStateFormat),
            YesNo(receipt.SourceDrained),
            YesNo(receipt.SourceLeaseReleased),
            YesNo(receipt.SourceHostClosed),
            YesNo(receipt.TargetWritersClosed)));
        lines.Add(string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ManagedMigrationReceiptFinalizeFormat),
            YesNo(receipt.TargetActivated),
            YesNo(receipt.MaintenanceReleased),
            YesNo(receipt.JournalFinalized)));
        lines.Add(_strings.Get(UiTextKey.ManagedMigrationNoUndo));
        return string.Join(Environment.NewLine, lines);
    }

    private string YesNo(bool? value) =>
        value is null
            ? _strings.Get(UiTextKey.ManagedMigrationUnknownValue)
            : value.Value
                ? _strings.Get(UiTextKey.ManagedMigrationYes)
                : _strings.Get(UiTextKey.ManagedMigrationNo);

    private string OutcomeText(ManagedSpaceMigrationOutcome outcome) =>
        _strings.Get(outcome switch
        {
            ManagedSpaceMigrationOutcome.Completed =>
                UiTextKey.ManagedMigrationOutcomeCompleted,
            ManagedSpaceMigrationOutcome.Declined =>
                UiTextKey.ManagedMigrationOutcomeDeclined,
            _ => UiTextKey.ManagedMigrationUnknownValue
        });

    private string OwnershipText(
        ManagedSpaceMaintenanceOwnership ownership) =>
        _strings.Get(ownership switch
        {
            ManagedSpaceMaintenanceOwnership.Old =>
                UiTextKey.ManagedMigrationOwnershipOld,
            ManagedSpaceMaintenanceOwnership.New =>
                UiTextKey.ManagedMigrationOwnershipNew,
            ManagedSpaceMaintenanceOwnership.Missing =>
                UiTextKey.ManagedMigrationOwnershipMissing,
            _ => UiTextKey.ManagedMigrationOwnershipUnknown
        });

    private (long Generation, CancellationTokenSource Operation)
        BeginOperation(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var operation = new CancellationTokenSource();
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_operationSync)
        {
            long generation = ++_operationGeneration;
            _activeOperation = operation;
            _activeCompletion = completion;
            _operationRunning = true;
            IsBusy = true;
            return (generation, operation);
        }
    }

    private bool IsCurrent(long generation)
    {
        lock (_operationSync)
            return generation == _operationGeneration;
    }

    private void CompleteOperation(
        long generation,
        CancellationTokenSource operation)
    {
        bool completedActive;
        TaskCompletionSource? completion;
        lock (_operationSync)
        {
            completedActive =
                ReferenceEquals(_activeOperation, operation);
            if (completedActive)
            {
                _activeOperation = null;
                completion = _activeCompletion;
                _activeCompletion = null;
                _operationRunning = false;
            }
            else
            {
                completion = null;
            }
        }
        operation.Dispose();
        if (completedActive
            || generation == Volatile.Read(ref _operationGeneration))
        {
            IsBusy = false;
        }
        if (completedActive)
            RelocateCommand.NotifyCanExecuteChanged();
        completion?.TrySetResult();
    }
}
