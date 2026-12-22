using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Migration;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Pages;

public interface IManagedSpaceMigrationRecoveryReviewPrompt
{
    Task<ManagedSpaceMigrationRecoveryDecision> ReviewAsync(
        ManagedSpaceMigrationRecoveryReview review,
        CancellationToken cancellationToken);
}

public sealed partial class ManagedSpaceMigrationRecoveryViewModel
    : ObservableObject
{
    private readonly IDesktopManagedSpaceMigrationRecoveryController
        _controller;
    private readonly IUiStringProvider _strings;
    private readonly object _operationSync = new();
    private CancellationTokenSource? _activeOperation;
    private long _operationGeneration;
    private bool _operationRunning;
    private bool _isBusy;
    private string _statusMessage = string.Empty;
    private string _resultText = string.Empty;
    private Visibility _resultVisibility = Visibility.Collapsed;
    private ManagedSpaceMigrationRecoveryCandidateViewModel? _selected;

    public ManagedSpaceMigrationRecoveryViewModel(
        IDesktopManagedSpaceMigrationRecoveryController controller,
        IUiStringProvider strings)
    {
        _controller = controller
            ?? throw new ArgumentNullException(nameof(controller));
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
        Heading = strings.Get(
            UiTextKey.ManagedMigrationRecoveryHeading);
        Description = strings.Get(
            UiTextKey.ManagedMigrationRecoveryDescription);
        RefreshLabel = strings.Get(
            UiTextKey.ManagedMigrationRecoveryRefresh);
        RecoverLabel = strings.Get(
            UiTextKey.ManagedMigrationRecoveryResume);
        StatusMessage = _controller.IsAvailable
            ? strings.Get(UiTextKey.ManagedMigrationRecoveryReady)
            : strings.Get(UiTextKey.ManagedMigrationRecoveryUnavailable);
    }

    public string Heading { get; }
    public string Description { get; }
    public string RefreshLabel { get; }
    public string RecoverLabel { get; }
    public bool IsAvailable => _controller.IsAvailable;

    public ObservableCollection<
        ManagedSpaceMigrationRecoveryCandidateViewModel> Candidates
    { get; } = [];

    public ManagedSpaceMigrationRecoveryCandidateViewModel? SelectedCandidate
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
                RecoverCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RefreshCommand.NotifyCanExecuteChanged();
                RecoverCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
                OnPropertyChanged(nameof(StatusVisibility));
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

    public bool CanRecover =>
        IsAvailable
        && !IsBusy
        && !_operationRunning
        && SelectedCandidate?.CanSelect == true;

    public async Task ActivateAsync(CancellationToken cancellationToken)
    {
        if (IsAvailable && Candidates.Count == 0)
            await RefreshAsync(cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (!CanRefresh)
            return;
        (long generation, CancellationTokenSource operation) =
            BeginOperation(cancellationToken);
        try
        {
            ResultVisibility = Visibility.Collapsed;
            StatusMessage = _strings.Get(
                UiTextKey.ManagedMigrationRecoveryLoading);
            IReadOnlyList<ManagedSpaceRelocationRecoverySummary> summaries =
                await _controller.ListAsync(operation.Token);
            if (!IsCurrent(generation))
                return;

            string? selectedId = SelectedCandidate?.MigrationId;
            Candidates.Clear();
            foreach (ManagedSpaceRelocationRecoverySummary summary in summaries)
            {
                Candidates.Add(new(
                    summary,
                    _strings));
            }
            SelectedCandidate = selectedId is null
                ? Candidates.FirstOrDefault(item => item.CanSelect)
                    ?? Candidates.FirstOrDefault()
                : Candidates.FirstOrDefault(item =>
                    StringComparer.OrdinalIgnoreCase.Equals(
                        item.MigrationId,
                        selectedId))
                    ?? Candidates.FirstOrDefault(item => item.CanSelect)
                    ?? Candidates.FirstOrDefault();
            StatusMessage = Candidates.Count == 0
                ? _strings.Get(
                    UiTextKey.ManagedMigrationRecoveryNone)
                : _strings.Get(
                    UiTextKey.ManagedMigrationRecoveryListLoaded);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (IsCurrent(generation))
            {
                StatusMessage = _strings.Get(
                    UiTextKey.ManagedMigrationRecoveryFailed);
            }
        }
        finally
        {
            CompleteOperation(generation, operation);
        }
    }

    private bool CanRefresh =>
        IsAvailable
        && !IsBusy
        && !_operationRunning;

    [RelayCommand(CanExecute = nameof(CanRecover))]
    private async Task RecoverAsync(CancellationToken cancellationToken)
    {
        if (!CanRecover
            || SelectedCandidate is not
                ManagedSpaceMigrationRecoveryCandidateViewModel selected)
        {
            return;
        }

        (long generation, CancellationTokenSource operation) =
            BeginOperation(cancellationToken);
        try
        {
            ResultVisibility = Visibility.Collapsed;
            ResultText = string.Empty;
            StatusMessage = _strings.Get(
                UiTextKey.ManagedMigrationRecoveryRunning);
            ManagedSpaceMigrationRecoveryResult result =
                await _controller.RecoverAsync(
                    selected.Request,
                    operation.Token);
            if (!IsCurrent(generation))
                return;

            ResultText = ReceiptText(result);
            ResultVisibility = Visibility.Visible;
            StatusMessage = _strings.Get(
                UiTextKey.ManagedMigrationRecoveryCompleted);
        }
        catch (OperationCanceledException)
            when (operation.IsCancellationRequested)
        {
            if (IsCurrent(generation))
            {
                StatusMessage = _strings.Get(
                    UiTextKey.ManagedMigrationRecoveryCancelled);
            }
        }
        catch (ManagedSpaceMigrationRecoveryException exception)
        {
            if (!IsCurrent(generation))
                return;
            ResultText = RecoveryFailureText(exception);
            ResultVisibility = Visibility.Visible;
            StatusMessage = _strings.Get(
                UiTextKey.ManagedMigrationRecoveryFailed);
        }
        catch (Exception)
        {
            if (IsCurrent(generation))
            {
                StatusMessage = _strings.Get(
                    UiTextKey.ManagedMigrationRecoveryFailed);
            }
        }
        finally
        {
            CompleteOperation(generation, operation);
        }
    }

    public async Task<Exception?> DetachViewAsync()
    {
        CancellationTokenSource? active;
        lock (_operationSync)
        {
            _operationGeneration++;
            active = _activeOperation;
        }
        if (active is null)
            return null;

        StatusMessage = _strings.Get(
            UiTextKey.ManagedMigrationRecoveryCancelled);
        IsBusy = false;
        try
        {
            active.Cancel();
        }
        catch (Exception exception)
        {
            return exception;
        }
        return null;
    }

    private string ReceiptText(
        ManagedSpaceMigrationRecoveryResult result)
    {
        string unknown =
            _strings.Get(UiTextKey.ManagedMigrationUnknownValue);
        return string.Join(
            Environment.NewLine,
            string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                _strings.Get(
                    UiTextKey.ManagedMigrationRecoveryOutcomeFormat),
                result.Outcome),
            string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                _strings.Get(
                    UiTextKey.ManagedMigrationRecoveryEpochFormat),
                result.Receipt.RecoveryEpoch?.ToString()
                    ?? unknown),
            string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                _strings.Get(
                    UiTextKey.ManagedMigrationRecoveryCheckpointFormat),
                result.Review.Checkpoint),
            string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                _strings.Get(
                    UiTextKey.ManagedMigrationRecoveryReleasedFormat),
                YesNo(result.Receipt.RecoveryReleased),
                YesNo(result.Receipt.SourceActivated)));
    }

    private string RecoveryFailureText(
        ManagedSpaceMigrationRecoveryException failure) =>
        string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            _strings.Get(
                UiTextKey.ManagedMigrationRecoveryFailureFormat),
            failure.Code,
            failure.Phase,
            failure.Receipt.CheckpointValidated,
            failure.Receipt.RecoveryReleased);

    private string YesNo(bool? value) =>
        value is null
            ? _strings.Get(UiTextKey.ManagedMigrationUnknownValue)
            : value.Value
                ? _strings.Get(UiTextKey.ManagedMigrationYes)
                : _strings.Get(UiTextKey.ManagedMigrationNo);

    private (long Generation, CancellationTokenSource Operation)
        BeginOperation(CancellationToken cancellationToken)
    {
        var operation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
        lock (_operationSync)
        {
            _activeOperation = operation;
            _operationRunning = true;
            IsBusy = true;
            return (++_operationGeneration, operation);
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
        bool current;
        lock (_operationSync)
        {
            current = generation == _operationGeneration
                && ReferenceEquals(_activeOperation, operation);
            if (ReferenceEquals(_activeOperation, operation))
            {
                _activeOperation = null;
                _operationRunning = false;
            }
        }
        operation.Dispose();
        if (current)
        {
            IsBusy = false;
        }
        if (ReferenceEquals(_activeOperation, null) && !_operationRunning)
        {
            RefreshCommand.NotifyCanExecuteChanged();
            RecoverCommand.NotifyCanExecuteChanged();
        }
    }
}

public sealed class ManagedSpaceMigrationRecoveryCandidateViewModel
{
    private readonly ManagedSpaceRelocationRecoverySummary _summary;
    private readonly IUiStringProvider _strings;

    public ManagedSpaceMigrationRecoveryCandidateViewModel(
        ManagedSpaceRelocationRecoverySummary summary,
        IUiStringProvider strings)
    {
        _summary = summary
            ?? throw new ArgumentNullException(nameof(summary));
        _strings = strings ?? throw new ArgumentNullException(nameof(strings));
    }

    public string MigrationId => _summary.MigrationId.ToString("D");
    public string MaintenanceEpoch =>
        _summary.SelectedMaintenanceEpoch.ToString("D");
    public string RegistrySha256 => _summary.RegistryRawSha256;
    public SpaceId SpaceId => _summary.SpaceId;
    public bool CanSelect => _summary.CanSelect;

    public ManagedSpaceMigrationRecoveryRequest Request =>
        new(
            _summary.MigrationId,
            _summary.SelectedMaintenanceEpoch,
            _summary.RegistryRawSha256);

    public string Title => string.Format(
        System.Globalization.CultureInfo.CurrentCulture,
        _strings.Get(UiTextKey.ManagedMigrationRecoveryCandidateFormat),
        _summary.SpaceId,
        _summary.MigrationId);

    public string FactsText => string.Join(
        Environment.NewLine,
        string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ManagedMigrationRecoveryFactsFormat),
            _summary.Ownership,
            _summary.Checkpoint,
            _summary.RegistryGeneration,
            _summary.RegistryRawSha256),
        string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ManagedMigrationRecoveryRootsFormat),
            _summary.SourceContext?.DataRoot.CanonicalPath
                ?? _strings.Get(UiTextKey.ManagedMigrationUnknownValue),
            Environment.NewLine,
            _summary.TargetContext?.DataRoot.CanonicalPath
                ?? _strings.Get(UiTextKey.ManagedMigrationUnknownValue)),
        string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.ManagedMigrationRecoveryBlocksFormat),
            _summary.Blocks.Count == 0
                ? _strings.Get(UiTextKey.ManagedMigrationRecoveryNoBlocks)
                : string.Join(
                    ", ",
                    _summary.Blocks.Select(block => block.Code))),
        string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.ManagedMigrationRecoverySourceHostClosedFormat),
            YesNo(_summary.SourceHostClosed)),
        string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            _strings.Get(
                UiTextKey.ManagedMigrationRecoveryPublicationUnknownFormat),
            YesNo(_summary.PublicationUnknown)));

    private string YesNo(bool? value) =>
        value is null
            ? _strings.Get(UiTextKey.ManagedMigrationUnknownValue)
            : value.Value
                ? _strings.Get(UiTextKey.ManagedMigrationYes)
                : _strings.Get(UiTextKey.ManagedMigrationNo);
}
