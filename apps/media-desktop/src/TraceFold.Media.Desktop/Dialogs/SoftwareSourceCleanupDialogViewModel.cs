using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Software;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Dialogs;

/// <summary>
/// A stable list of failures observed by the cleanup dialog. It retains typed
/// exceptions and their resources; it never disposes or transfers ownership.
/// </summary>
public sealed class SoftwareSourceCleanupFailureHolderList
    : IReadOnlyList<Exception>
{
    private readonly object _sync = new();
    private readonly List<Exception> _items = [];

    public Exception this[int index]
    {
        get
        {
            lock (_sync)
                return _items[index];
        }
    }

    public int Count
    {
        get
        {
            lock (_sync)
                return _items.Count;
        }
    }

    public IEnumerator<Exception> GetEnumerator()
    {
        Exception[] snapshot;
        lock (_sync)
            snapshot = _items.ToArray();
        return ((IEnumerable<Exception>)snapshot).GetEnumerator();
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
        GetEnumerator();

    internal void Add(Exception error)
    {
        lock (_sync)
        {
            if (!_items.Any(item => ReferenceEquals(item, error)))
                _items.Add(error);
        }
    }
}

public enum SoftwareSourceCleanupAttemptOutcome
{
    Pending,
    Declined,
    Unknown
}

public sealed record SoftwareSourceCleanupAttemptObservation(
    Guid ImportOperationId,
    Guid PackageId,
    string IntentFingerprint,
    SoftwarePublishedBinding Published,
    SoftwareSourceCleanupAttemptOutcome Outcome,
    Exception? Failure);

public sealed class SoftwareSourceCleanupAttemptObservationList
    : IReadOnlyList<SoftwareSourceCleanupAttemptObservation>
{
    private readonly object _sync = new();
    private readonly List<SoftwareSourceCleanupAttemptObservation>
        _items = [];

    public SoftwareSourceCleanupAttemptObservation this[int index]
    {
        get
        {
            lock (_sync)
                return _items[index];
        }
    }

    public int Count
    {
        get
        {
            lock (_sync)
                return _items.Count;
        }
    }

    public IEnumerator<SoftwareSourceCleanupAttemptObservation>
        GetEnumerator()
    {
        SoftwareSourceCleanupAttemptObservation[] snapshot;
        lock (_sync)
            snapshot = _items.ToArray();
        return ((IEnumerable<
            SoftwareSourceCleanupAttemptObservation>)snapshot)
            .GetEnumerator();
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
        GetEnumerator();

    internal void Begin(SoftwareSourceCleanupObservation observation)
    {
        lock (_sync)
            _items.Add(new(
                observation.ImportOperationId,
                observation.PackageId,
                observation.Intent.Fingerprint,
                observation.Published
                    ?? throw new SoftwareImportException(
                        SoftwareImportCode.InvalidRequest,
                        SoftwareImportPhase.Cleanup,
                        SoftwareImportCommitKnowledge.Unknown),
                SoftwareSourceCleanupAttemptOutcome.Pending,
                Failure: null));
    }

    internal void Complete(Exception? failure)
    {
        lock (_sync)
        {
            if (_items[^1].Outcome
                != SoftwareSourceCleanupAttemptOutcome.Pending)
            {
                return;
            }
            _items[^1] = _items[^1] with
            {
                Outcome = SoftwareSourceCleanupAttemptOutcome.Declined,
                Failure = failure
            };
        }
    }

    internal void CompleteUnknown(Exception failure)
    {
        lock (_sync)
        {
            if (_items[^1].Outcome
                != SoftwareSourceCleanupAttemptOutcome.Pending)
            {
                return;
            }
            _items[^1] = _items[^1] with
            {
                Outcome = SoftwareSourceCleanupAttemptOutcome.Unknown,
                Failure = failure
            };
        }
    }
}

/// <summary>
/// One post-import source cleanup choice. Closing keeps the source without a
/// durable decision. Only the explicit Keep command writes the cleanup state.
/// </summary>
public sealed partial class SoftwareSourceCleanupDialogViewModel
    : ObservableObject
{
    private readonly ISoftwareSourceCleanupService _service;
    private readonly IUiStringProvider _strings;
    private readonly ILogger<SoftwareSourceCleanupDialogViewModel>? _logger;
    private readonly SemaphoreSlim _keepGate = new(1, 1);
    private SoftwareSourceCleanupObservation _observation;
    private bool _isBusy;
    private bool _wasCancelled;
    private bool _wasClosed;
    private bool _wasDeclined;
    private bool _wasKeepSubmitted;
    private bool _closeRequestedAfterKeep;
    private Exception? _lastFailure;
    private string? _lastErrorCode;
    private string _statusMessage;

    public SoftwareSourceCleanupDialogViewModel(
        ISoftwareSourceCleanupService service,
        SoftwareSourceCleanupTarget target,
        IUiStringProvider strings,
        ILogger<SoftwareSourceCleanupDialogViewModel>? logger = null)
    {
        _service = service
            ?? throw new ArgumentNullException(nameof(service));
        Target = target
            ?? throw new ArgumentNullException(nameof(target));
        _strings = strings
            ?? throw new ArgumentNullException(nameof(strings));
        _logger = logger;
        _observation = target.Observation;
        _statusMessage = DecisionText;
    }

    public event EventHandler? CloseRequested;

    public SoftwareSourceCleanupTarget Target { get; }

    public SoftwareSourceCleanupObservation Observation => _observation;

    public string Title =>
        _strings.Get(UiTextKey.SoftwareSourceCleanupTitle);

    public string Description =>
        _strings.Get(UiTextKey.SoftwareSourceCleanupDescription);

    public string SourceHeading =>
        _strings.Get(UiTextKey.SoftwareSourceCleanupSourceHeading);

    public string SourceText => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(UiTextKey.SoftwareSourceCleanupSourceFormat),
        SourceKindText,
        Observation.Intent.Source.SourceFullPath);

    public string SourceStatsText => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(UiTextKey.SoftwareSourceCleanupSourceStatsFormat),
        Observation.Intent.Source.FileCount,
        Observation.Intent.Source.DirectoryCount,
        Observation.Intent.Source.TotalFileBytes);

    public string PublishedHeading =>
        _strings.Get(UiTextKey.SoftwareSourceCleanupPublishedHeading);

    public string PublishedPayloadText => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(UiTextKey.SoftwareSourceCleanupPublishedFormat),
        Observation.Published?.ObservedPayloadRelativePath ?? string.Empty);

    public string PublishedAtText => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(UiTextKey.SoftwareSourceCleanupPublishedAtFormat),
        (Observation.Published?.VerifiedAtUtc
            ?? DateTimeOffset.MinValue).ToLocalTime());

    public string IdentityText => string.Format(
        CultureInfo.CurrentCulture,
        _strings.Get(UiTextKey.SoftwareSourceCleanupIdentityFormat),
        Observation.Intent.DisplayName,
        Observation.ImportOperationId.ToString("D"),
        Observation.PackageId.ToString("D"));

    public string DecisionHeading =>
        _strings.Get(UiTextKey.SoftwareSourceCleanupDecisionHeading);

    public string DecisionText =>
        _strings.Get(Observation.State == SoftwareSourceCleanupState.Declined
            ? UiTextKey.SoftwareSourceCleanupDecisionDeclined
            : UiTextKey.SoftwareSourceCleanupDecisionKept);

    public string KeepExplanation =>
        _strings.Get(UiTextKey.SoftwareSourceCleanupKeepExplanation);

    public string KeepLabel =>
        _strings.Get(UiTextKey.SoftwareSourceCleanupKeep);

    public string CloseLabel =>
        _strings.Get(UiTextKey.SoftwareSourceCleanupClose);

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value))
                return;
            OnPropertyChanged(nameof(BusyVisibility));
            OnPropertyChanged(nameof(CanClose));
            KeepSourceCommand.NotifyCanExecuteChanged();
        }
    }

    public Visibility BusyVisibility => IsBusy
        ? Visibility.Visible
        : Visibility.Collapsed;

    public bool WasCancelled => _wasCancelled;

    public bool WasClosed => _wasClosed;

    public bool WasDeclined => _wasDeclined;

    public bool WasKeepSubmitted => _wasKeepSubmitted;

    public bool CloseRequestedAfterKeep => _closeRequestedAfterKeep;

    public Exception? LastFailure => _lastFailure;

    public string? LastErrorCode => _lastErrorCode;

    public SoftwareSourceCleanupFailureHolderList FailureHolders
    {
        get;
    } = new();

    public SoftwareSourceCleanupAttemptObservationList KeepAttempts
    {
        get;
    } = new();

    public bool CanKeep =>
        !IsBusy
        && !WasDeclined
        && !WasKeepSubmitted
        && !WasCancelled
        && !WasClosed
        && IsEligibleKeep(Observation);

    public bool CanClose => true;

    private string SourceKindText =>
        _strings.Get(UiTextKey.SoftwareSourceCleanupSourceDirectory);

    [RelayCommand(
        CanExecute = nameof(CanKeep),
        AllowConcurrentExecutions = false)]
    private Task KeepSourceAsync() => KeepSourceCoreAsync();

    private async Task KeepSourceCoreAsync()
    {
        if (!_keepGate.Wait(0))
            return;

        SoftwareSourceCleanupObservation expected = Observation;
        if (WasKeepSubmitted
            || WasDeclined
            || WasCancelled
            || WasClosed
            || !IsEligibleKeep(expected))
        {
            _keepGate.Release();
            return;
        }

        KeepAttempts.Begin(expected);
        _wasKeepSubmitted = true;
        OnPropertyChanged(nameof(WasKeepSubmitted));
        IsBusy = true;
        StatusMessage =
            _strings.Get(UiTextKey.SoftwareSourceCleanupWorking);
        try
        {
            var request = new SoftwareSourceKeepRequest(
                expected.ImportOperationId,
                expected.PackageId,
                expected.Intent.Fingerprint,
                expected.Published
                    ?? throw InvalidObservation(),
                expected.State);
            SoftwareSourceCleanupObservation updated =
                await _service.KeepAsync(request, CancellationToken.None);
            if (!IsDeclinedReadback(updated, expected))
                throw ContractFailure();

            KeepAttempts.Complete(failure: null);
            ApplyDeclined(updated);
        }
        catch (Exception error)
        {
            RememberFailure(error);
            _lastFailure = error;
            _lastErrorCode = ErrorCode(error);
            _logger?.LogError(
                error,
                "SoftwareSourceCleanupKeepFailed ErrorCode={ErrorCode}",
                _lastErrorCode);

            SoftwareSourceCleanupObservation? readback =
                await TryReadDeclinedAsync(expected);
            if (readback is not null)
            {
                KeepAttempts.Complete(error);
                ApplyDeclined(readback);
                return;
            }

            KeepAttempts.CompleteUnknown(error);
            StatusMessage =
                _strings.Get(UiTextKey.SoftwareSourceCleanupUnknown);
        }
        finally
        {
            IsBusy = false;
            _keepGate.Release();
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    public void RequestCancellation()
    {
        if (WasDeclined)
            return;
        if (WasKeepSubmitted)
        {
            _closeRequestedAfterKeep = true;
            OnPropertyChanged(nameof(CloseRequestedAfterKeep));
            return;
        }
        _wasCancelled = true;
        _wasClosed = true;
        StatusMessage =
            _strings.Get(UiTextKey.SoftwareSourceCleanupCancelled);
        OnPropertyChanged(nameof(WasCancelled));
        OnPropertyChanged(nameof(WasClosed));
        OnPropertyChanged(nameof(CanKeep));
        KeepSourceCommand.NotifyCanExecuteChanged();
    }

    public void MarkClosedWithoutDecision()
    {
        if (WasDeclined)
            return;
        if (WasKeepSubmitted)
        {
            _closeRequestedAfterKeep = true;
            OnPropertyChanged(nameof(CloseRequestedAfterKeep));
            return;
        }
        if (_wasClosed)
            return;
        _wasClosed = true;
        OnPropertyChanged(nameof(WasClosed));
        OnPropertyChanged(nameof(CanKeep));
        KeepSourceCommand.NotifyCanExecuteChanged();
    }

    internal void RememberDetachedFailure(Exception error)
        => RememberFailure(error);

    private async Task<SoftwareSourceCleanupObservation?>
        TryReadDeclinedAsync(SoftwareSourceCleanupObservation expected)
    {
        try
        {
            SoftwareSourceCleanupObservation? current =
                await _service.ReadAsync(
                    expected.ImportOperationId,
                    CancellationToken.None);
            return IsDeclinedReadback(current, expected)
                ? current
                : null;
        }
        catch (Exception readError)
        {
            RememberFailure(readError);
            _lastErrorCode ??= ErrorCode(readError);
            _logger?.LogError(
                readError,
                "SoftwareSourceCleanupReadbackFailed ErrorCode={ErrorCode}",
                ErrorCode(readError));
            return null;
        }
    }

    private void ApplyDeclined(SoftwareSourceCleanupObservation observation)
    {
        _observation = observation;
        _wasDeclined = true;
        StatusMessage =
            _strings.Get(UiTextKey.SoftwareSourceCleanupDeclined);
        OnPropertyChanged(nameof(Observation));
        OnPropertyChanged(nameof(DecisionText));
        OnPropertyChanged(nameof(WasDeclined));
        OnPropertyChanged(nameof(CanKeep));
        KeepSourceCommand.NotifyCanExecuteChanged();
    }

    private static bool IsEligibleKeep(
        SoftwareSourceCleanupObservation observation) =>
        observation.Eligibility == SoftwareSourceCleanupEligibility.Eligible
        && observation.State == SoftwareSourceCleanupState.Kept
        && observation.CommitKnowledge == SoftwareImportCommitKnowledge.Confirmed
        && observation.Intent.Source.SourceKind
            == SoftwarePackageSourceKind.Directory
        && observation.Published is not null;

    private static bool IsDeclinedReadback(
        SoftwareSourceCleanupObservation? observation,
        SoftwareSourceCleanupObservation expected) =>
        observation is not null
        && observation.ImportOperationId == expected.ImportOperationId
        && observation.PackageId == expected.PackageId
        && observation.Intent.ImportOperationId
            == expected.Intent.ImportOperationId
        && observation.Intent.ProposedPackageId
            == expected.Intent.ProposedPackageId
        && string.Equals(
            observation.Intent.Fingerprint,
            expected.Intent.Fingerprint,
            StringComparison.Ordinal)
        && observation.Published == expected.Published
        && observation.Intent.Source.SourceKind
            == SoftwarePackageSourceKind.Directory
        && observation.State == SoftwareSourceCleanupState.Declined
        && observation.Eligibility
            == SoftwareSourceCleanupEligibility.AlreadyDeclined
        && observation.CommitKnowledge
            == SoftwareImportCommitKnowledge.Confirmed;

    private void RememberFailure(Exception error)
    {
        FailureHolders.Add(error);
        if (error is SoftwareImportException typed)
        {
            foreach (Exception cleanup in typed.CleanupFailures)
                RememberFailure(cleanup);
        }
    }

    private static string ErrorCode(Exception error) =>
        error is SoftwareImportException exception
            ? exception.Code
            : "software.source_cleanup.unknown";

    private static SoftwareImportException InvalidObservation() =>
        new(
            SoftwareImportCode.InvalidRequest,
            SoftwareImportPhase.Cleanup,
            SoftwareImportCommitKnowledge.Unknown);

    private static SoftwareImportException ContractFailure() =>
        new(
            SoftwareImportCode.StoreContract,
            SoftwareImportPhase.Cleanup,
            SoftwareImportCommitKnowledge.Unknown);
}
