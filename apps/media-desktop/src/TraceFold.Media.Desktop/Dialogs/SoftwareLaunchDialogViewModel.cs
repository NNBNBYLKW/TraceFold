using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Desktop.Localization;

namespace TraceFold.Media.Desktop.Dialogs;

public sealed record SoftwareLaunchChoiceItem(
    int Ordinal,
    string SafeLabel,
    string DisplayLabel);

/// <summary>
/// Stable holder set shared with the owning Library view model. Entries may be
/// appended after a dialog result is captured, and the set remains enumerable
/// without transferring or disposing any retained resource.
/// </summary>
public sealed class SoftwareLaunchFailureHolderList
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

public enum SoftwareLaunchAttemptObservationState
{
    Pending,
    Started,
    Existing,
    NotStarted,
    Blocked,
    Unsupported,
    Unknown
}

public sealed record SoftwareLaunchAttemptObservation(
    Guid LaunchId,
    SoftwareLaunchAttemptObservationState State,
    SoftwareLaunchLedgerRecord? Record,
    Exception? Failure);

/// <summary>
/// Stable launch-attempt observations shared with the Library view model. A
/// late service acknowledgement updates the same object graph.
/// </summary>
public sealed class SoftwareLaunchAttemptObservationList
    : IReadOnlyList<SoftwareLaunchAttemptObservation>
{
    private readonly object _sync = new();
    private readonly List<Guid> _order = [];
    private readonly Dictionary<Guid, SoftwareLaunchAttemptObservation>
        _attempts = [];

    public SoftwareLaunchAttemptObservation this[int index]
    {
        get
        {
            lock (_sync)
                return _attempts[_order[index]];
        }
    }

    public int Count
    {
        get
        {
            lock (_sync)
                return _order.Count;
        }
    }

    public IEnumerator<SoftwareLaunchAttemptObservation> GetEnumerator()
    {
        SoftwareLaunchAttemptObservation[] snapshot;
        lock (_sync)
        {
            snapshot = _order
                .Select(launchId => _attempts[launchId])
                .ToArray();
        }
        return ((IEnumerable<SoftwareLaunchAttemptObservation>)snapshot)
            .GetEnumerator();
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
        GetEnumerator();

    internal void Begin(Guid launchId)
    {
        lock (_sync)
        {
            if (_attempts.ContainsKey(launchId))
                return;
            _order.Add(launchId);
            _attempts[launchId] = new(
                launchId,
                SoftwareLaunchAttemptObservationState.Pending,
                Record: null,
                Failure: null);
        }
    }

    internal void Complete(
        Guid launchId,
        SoftwareLaunchProducerStatus status,
        SoftwareLaunchLedgerRecord? record,
        Exception? failure)
    {
        lock (_sync)
        {
            if (_attempts.TryGetValue(launchId, out var confirmed)
                && confirmed.State
                    is SoftwareLaunchAttemptObservationState.Started
                    or SoftwareLaunchAttemptObservationState.Existing)
            {
                return;
            }
            if (!_attempts.ContainsKey(launchId))
                _order.Add(launchId);
            _attempts[launchId] = new(
                launchId,
                status switch
                {
                    SoftwareLaunchProducerStatus.Started =>
                        SoftwareLaunchAttemptObservationState.Started,
                    SoftwareLaunchProducerStatus.Existing =>
                        SoftwareLaunchAttemptObservationState.Existing,
                    SoftwareLaunchProducerStatus.NotStarted =>
                        SoftwareLaunchAttemptObservationState.NotStarted,
                    SoftwareLaunchProducerStatus.Blocked =>
                        SoftwareLaunchAttemptObservationState.Blocked,
                    SoftwareLaunchProducerStatus.Unsupported =>
                        SoftwareLaunchAttemptObservationState.Unsupported,
                    _ => SoftwareLaunchAttemptObservationState.Unknown
                },
                record,
                failure);
        }
    }

    internal void CompleteUnknown(Guid launchId, Exception failure)
    {
        lock (_sync)
        {
            if (_attempts.TryGetValue(launchId, out var current)
                && current.State
                    != SoftwareLaunchAttemptObservationState.Pending)
            {
                return;
            }
            if (!_attempts.ContainsKey(launchId))
                _order.Add(launchId);
            _attempts[launchId] = new(
                launchId,
                SoftwareLaunchAttemptObservationState.Unknown,
                Record: null,
                failure);
        }
    }
}

/// <summary>
/// One software-launch dialog interaction. It owns only the visible query and
/// request cancellation; the Host service owns accepted runs and their cleanup.
/// </summary>
public sealed partial class SoftwareLaunchDialogViewModel : ObservableObject
{
    private readonly ISoftwareLaunchChoiceReader _choiceReader;
    private readonly ISoftwareLaunchService _launchService;
    private readonly IUiStringProvider _strings;
    private readonly ILogger<SoftwareLaunchDialogViewModel>? _logger;
    private readonly SoftwareLaunchPresentationSnapshot? _presentation;
    private readonly object _requestSync = new();
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private CancellationTokenSource? _requestCancellation;
    private SoftwareLaunchTarget? _target;
    private SoftwareLaunchEntryBinding? _entryBinding;
    private SoftwareLaunchChoiceItem? _verifiedEntry;
    private SoftwareLaunchChoiceItem? _selectedChoice;
    private LaunchTuple? _lastLaunchTuple;
    private Guid _launchId;
    private long _generation;
    private string _statusMessage = string.Empty;
    private bool _isLoading;
    private bool _isStarting;
    private bool _isClosed;
    private bool _wasCancelled;
    private bool _wasStarted;
    private bool _wasExisting;
    private Exception? _lastFailure;
    private string? _lastErrorCode;

    public SoftwareLaunchDialogViewModel(
        ISoftwareLaunchChoiceReader choiceReader,
        ISoftwareLaunchService launchService,
        IUiStringProvider strings,
        ILogger<SoftwareLaunchDialogViewModel>? logger = null,
        SoftwareLaunchPresentationSnapshot? presentation = null)
    {
        _choiceReader = choiceReader
            ?? throw new ArgumentNullException(nameof(choiceReader));
        _launchService = launchService
            ?? throw new ArgumentNullException(nameof(launchService));
        _strings = strings
            ?? throw new ArgumentNullException(nameof(strings));
        _logger = logger;
        _presentation = presentation;
    }

    public ObservableCollection<SoftwareLaunchChoiceItem> Choices
    {
        get;
    } = [];

    public SoftwareLaunchTarget? Target => _target;

    public string VerifiedEntryText =>
        _verifiedEntry?.DisplayLabel ?? string.Empty;

    public Visibility VerifiedEntryVisibility =>
        _verifiedEntry is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility IdentityVisibility =>
        _presentation is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string IdentityHeading =>
        _strings.Get(UiTextKey.SoftwareLaunchIdentityHeading);

    public string SpaceNameLabel =>
        _strings.Get(UiTextKey.SoftwareLaunchIdentitySpaceNameLabel);

    public string SpaceIdLabel =>
        _strings.Get(UiTextKey.SoftwareLaunchIdentitySpaceIdLabel);

    public string PackageNameLabel =>
        _strings.Get(UiTextKey.SoftwareLaunchIdentityPackageNameLabel);

    public string PackageFilenameLabel =>
        _strings.Get(UiTextKey.SoftwareLaunchIdentityPackageFilenameLabel);

    public string SelectedEntryLabel =>
        _strings.Get(UiTextKey.SoftwareLaunchIdentitySelectedEntryLabel);

    public string SpaceDisplayName =>
        _presentation?.Space.DisplayName ?? string.Empty;

    public string SpaceFullId =>
        _presentation?.Space.FullSpaceId ?? string.Empty;

    public string SpaceAccessibleName =>
        _presentation?.Space.AccessibleName ?? string.Empty;

    public string SpaceIdAccessibleName =>
        _presentation?.Space.IdAccessibleName ?? string.Empty;

    public string PackageDisplayName =>
        _presentation?.Package.DisplayName ?? string.Empty;

    public string PackageActualFilename =>
        _presentation?.Package.ActualFilename ?? string.Empty;

    public string SelectedEntryText =>
        SelectedChoice is { } choice
            && IsCurrentChoiceReference(choice)
            ? choice.DisplayLabel
            : _strings.Get(
                UiTextKey.SoftwareLaunchIdentityNoEntrySelected);

    public SoftwareLaunchChoiceItem? SelectedChoice
    {
        get => _selectedChoice;
        set
        {
            SoftwareLaunchChoiceItem? accepted =
                value is null || IsCurrentChoiceReference(value)
                    ? value
                    : null;
            if (!SetProperty(ref _selectedChoice, accepted))
                return;

            CancelActiveRequestForUiChange();
            _launchId = Guid.Empty;
            _lastLaunchTuple = null;
            _wasCancelled = false;
            _wasStarted = false;
            _wasExisting = false;
            StatusMessage = value is null
                ? string.Empty
                : _strings.Get(UiTextKey.SoftwareLaunchSelectionReady);
            OnPropertyChanged(nameof(SelectedEntryText));
            NotifyCommandState();
        }
    }

    public string Title => _strings.Get(UiTextKey.SoftwareLaunchTitle);

    public string Description =>
        _strings.Get(UiTextKey.SoftwareLaunchDescription);

    public string ChoiceLabel =>
        _strings.Get(UiTextKey.SoftwareLaunchChoiceLabel);

    public string RefreshLabel =>
        _strings.Get(UiTextKey.SoftwareLaunchRefresh);

    public string StartLabel =>
        _strings.Get(UiTextKey.SoftwareLaunchStart);

    public string CloseLabel =>
        _strings.Get(UiTextKey.SoftwareLaunchClose);

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (!SetProperty(ref _isLoading, value))
                return;
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(BusyVisibility));
            NotifyCommandState();
        }
    }

    public bool IsStarting
    {
        get => _isStarting;
        private set
        {
            if (!SetProperty(ref _isStarting, value))
                return;
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(BusyVisibility));
            NotifyCommandState();
        }
    }

    public bool IsBusy => IsLoading || IsStarting;

    public bool IsClosed => _isClosed;

    public bool WasCancelled => _wasCancelled;

    public bool WasStarted => _wasStarted;

    public bool WasExisting => _wasExisting;

    public Exception? LastFailure => _lastFailure;

    public SoftwareLaunchFailureHolderList FailureHolders { get; } = new();

    public SoftwareLaunchAttemptObservationList StartAttempts
    {
        get;
    } = new();

    public string? LastErrorCode => _lastErrorCode;

    public bool HasChoices => Choices.Count > 0;

    public bool CanRefresh =>
        !IsBusy && !IsClosed && _target is not null;

    public bool CanSelect =>
        !IsBusy && !IsClosed && HasChoices;

    public bool CanStart =>
        !IsBusy && !IsClosed && _target is not null
        && IsCurrentChoiceReference(SelectedChoice)
        && (_entryBinding is null
            || ReferenceEquals(_verifiedEntry, SelectedChoice));

    public Visibility BusyVisibility => IsBusy
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility ChoicesVisibility => HasChoices
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Task LoadAsync(
        SoftwareLaunchTarget target,
        CancellationToken cancellationToken) =>
        LoadCoreAsync(target, entryBinding: null, cancellationToken);

    public Task LoadEntryReviewAsync(
        SoftwareLaunchEntryBinding binding,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(binding);
        SoftwareLaunchTarget target = binding.Target
            ?? throw new ArgumentException(
                "An entry binding requires a launch target.",
                nameof(binding));
        return LoadCoreAsync(target, binding, cancellationToken);
    }

    private async Task LoadCoreAsync(
        SoftwareLaunchTarget target,
        SoftwareLaunchEntryBinding? entryBinding,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        cancellationToken.ThrowIfCancellationRequested();

        CancellationTokenSource request;
        long generation;
        lock (_requestSync)
        {
            if (_isClosed)
                return;
            _requestCancellation?.Cancel();
            request = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);
            _requestCancellation = request;
            _target = target;
            _entryBinding = entryBinding;
            _generation++;
            generation = _generation;
        }

        ClearChoicesAndAttempt();
        _lastFailure = null;
        _lastErrorCode = null;
        _wasCancelled = false;
        IsLoading = true;
        StatusMessage = _strings.Get(UiTextKey.SoftwareLaunchLoading);
        try
        {
            if (target.AssetId == Guid.Empty
                || target.MetadataVersion < 0
                || target.LifecycleVersion is not > 0)
            {
                if (IsCurrentLoad(generation, target, entryBinding))
                {
                    StatusMessage =
                        _strings.Get(UiTextKey.SoftwareLaunchUnavailable);
                    _lastErrorCode = "software.launch.target_unavailable";
                }
                return;
            }
            if (_presentation is not null
                && !SoftwareLaunchPresentationRules.MatchesTarget(
                    _presentation,
                    target))
            {
                if (IsCurrentLoad(generation, target, entryBinding))
                {
                    StatusMessage =
                        _strings.Get(UiTextKey.SoftwareLaunchChanged);
                    _lastErrorCode =
                        WindowsSoftwareLaunchDialogService
                            .PresentationUnavailableCode;
                }
                return;
            }
            if (entryBinding is not null
                && !IsValidEntryBinding(entryBinding, target))
            {
                if (IsCurrentLoad(generation, target, entryBinding))
                {
                    StatusMessage =
                        _strings.Get(UiTextKey.SoftwareLaunchChanged);
                    _lastErrorCode =
                        WindowsSoftwareLaunchDialogService
                            .EntryBindingChangedCode;
                }
                return;
            }

            SoftwareLaunchChoices result =
                await _choiceReader.ReadAsync(
                    target.AssetId,
                    target.MetadataVersion,
                    target.LifecycleVersion.Value,
                    request.Token);
            if (request.IsCancellationRequested)
            {
                if (IsCurrentLoad(generation, target, entryBinding))
                {
                    _wasCancelled = true;
                    StatusMessage =
                        _strings.Get(UiTextKey.SoftwareLaunchCancelled);
                }
                return;
            }
            if (!IsCurrentLoad(generation, target, entryBinding))
                return;
            if (result.AssetId != target.AssetId
                || result.MetadataVersion != target.MetadataVersion
                || result.LifecycleVersion
                    != target.LifecycleVersion.Value)
            {
                StatusMessage =
                    _strings.Get(UiTextKey.SoftwareLaunchChanged);
                _lastErrorCode =
                    WindowsSoftwareLaunchDialogService
                        .EntryBindingChangedCode;
                return;
            }

            if (entryBinding is not null)
            {
                SoftwareLaunchChoice? match = FindExactChoice(
                    result.Entries,
                    entryBinding);
                if (match is null)
                {
                    StatusMessage =
                        _strings.Get(UiTextKey.SoftwareLaunchChanged);
                    _lastErrorCode =
                        WindowsSoftwareLaunchDialogService
                            .EntryBindingChangedCode;
                    NotifyChoiceState();
                    return;
                }

                SoftwareLaunchChoiceItem verified =
                    CreateChoiceItem(match);
                Choices.Add(verified);
                _verifiedEntry = verified;
                _lastErrorCode = null;
                StatusMessage =
                    _strings.Get(UiTextKey.SoftwareLaunchReady);
                NotifyChoiceState();
                return;
            }

            SoftwareLaunchChoiceItem[] choices = result.Entries
                .Select(CreateChoiceItem)
                .ToArray();
            foreach (SoftwareLaunchChoiceItem choice in choices)
                Choices.Add(choice);
            SelectedChoice = null;
            if (choices.Length == 0)
            {
                _lastErrorCode =
                    nameof(SoftwareLaunchErrorCode.NoLaunchConfig);
            }
            StatusMessage = choices.Length == 0
                ? _strings.Get(UiTextKey.SoftwareLaunchNoLaunchConfig)
                : _strings.Get(UiTextKey.SoftwareLaunchReady);
            NotifyChoiceState();
        }
        catch (OperationCanceledException)
            when (request.IsCancellationRequested)
        {
            if (IsCurrentLoad(generation, target, entryBinding))
            {
                _wasCancelled = true;
                StatusMessage =
                    _strings.Get(UiTextKey.SoftwareLaunchCancelled);
            }
        }
        catch (Exception error)
        {
            RememberFailure(error);
            string errorCode = ErrorCode(error);
            _logger?.LogError(
                error,
                "SoftwareLaunchChoicesFailed ErrorCode={ErrorCode}",
                errorCode);
            if (IsCurrentLoad(generation, target, entryBinding))
            {
                _lastFailure = error;
                _lastErrorCode = errorCode;
                StatusMessage = FriendlyFailure(error);
            }
        }
        finally
        {
            lock (_requestSync)
            {
                if (ReferenceEquals(_requestCancellation, request))
                    _requestCancellation = null;
            }
            request.Dispose();
            if (IsCurrentLoad(generation, target, entryBinding))
            {
                IsLoading = false;
                NotifyChoiceState();
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync(CancellationToken cancellationToken)
    {
        SoftwareLaunchTarget? target;
        SoftwareLaunchEntryBinding? entryBinding;
        lock (_requestSync)
        {
            target = _target;
            entryBinding = _entryBinding;
        }
        if (target is null)
            return Task.CompletedTask;
        return entryBinding is null
            ? LoadAsync(target, cancellationToken)
            : LoadEntryReviewAsync(entryBinding, cancellationToken);
    }

    [RelayCommand(
        CanExecute = nameof(CanStart),
        AllowConcurrentExecutions = false)]
    private Task StartAsync() => StartCoreAsync();

    private async Task StartCoreAsync()
    {
        SoftwareLaunchChoiceItem? choice = SelectedChoice;
        SoftwareLaunchTarget? target = _target;
        if (choice is null
            || target is null
            || !IsCurrentChoiceReference(choice)
            || (_entryBinding is not null
                && !ReferenceEquals(_verifiedEntry, choice))
            || target.LifecycleVersion is not long lifecycleVersion
            || !_startGate.Wait(0))
        {
            return;
        }

        long generation;
        CancellationTokenSource request;
        lock (_requestSync)
        {
            if (_isClosed)
            {
                _startGate.Release();
                return;
            }
            if (_target != target
                || !IsCurrentChoiceReference(choice)
                || (_entryBinding is not null
                    && !ReferenceEquals(_verifiedEntry, choice)))
            {
                _startGate.Release();
                return;
            }
            _requestCancellation?.Cancel();
            request = new CancellationTokenSource();
            _requestCancellation = request;
            _generation++;
            generation = _generation;
        }

        var tuple = new LaunchTuple(
            target.AssetId,
            target.MetadataVersion,
            lifecycleVersion,
            choice.Ordinal);
        if (_lastLaunchTuple != tuple || _launchId == Guid.Empty)
        {
            _lastLaunchTuple = tuple;
            _launchId = Guid.NewGuid();
        }
        Guid launchId = _launchId;
        StartAttempts.Begin(launchId);
        _lastFailure = null;
        _lastErrorCode = null;
        _wasCancelled = false;
        _wasStarted = false;
        _wasExisting = false;
        IsStarting = true;
        StatusMessage = _strings.Get(UiTextKey.SoftwareLaunchStarting);
        try
        {
            SoftwareLaunchServiceResult result =
                await _launchService.StartAsync(
                    new SoftwareLaunchServiceRequest(
                        launchId,
                        target.AssetId,
                        target.MetadataVersion,
                        lifecycleVersion,
                        choice.Ordinal),
                    request.Token);
            if (result.PrimaryFailure is not null)
                RememberFailure(result.PrimaryFailure);
            StartAttempts.Complete(
                launchId,
                result.Status,
                result.Record,
                result.PrimaryFailure);
            if (request.IsCancellationRequested)
            {
                if (IsCurrent(
                        generation,
                        target,
                        choice.Ordinal))
                {
                    _wasCancelled = true;
                    StatusMessage =
                        _strings.Get(UiTextKey.SoftwareLaunchCancelled);
                }
                return;
            }
            if (!IsCurrent(
                    generation,
                    target,
                    choice.Ordinal))
            {
                return;
            }
            if (result.PrimaryFailure is not null)
                _lastFailure = result.PrimaryFailure;
            _lastErrorCode = result.ErrorCode;

            switch (result.Status)
            {
                case SoftwareLaunchProducerStatus.Started:
                    _wasStarted = true;
                    StatusMessage =
                        _strings.Get(UiTextKey.SoftwareLaunchStarted);
                    break;
                case SoftwareLaunchProducerStatus.Existing:
                    _wasExisting = true;
                    StatusMessage =
                        _strings.Get(UiTextKey.SoftwareLaunchExisting);
                    break;
                case SoftwareLaunchProducerStatus.Unknown:
                    _lastErrorCode ??= "software.launch.unknown";
                    StatusMessage =
                        _strings.Get(UiTextKey.SoftwareLaunchUnknown);
                    break;
                case SoftwareLaunchProducerStatus.Blocked:
                case SoftwareLaunchProducerStatus.Unsupported:
                    _lastErrorCode ??= "software.launch.unavailable";
                    StatusMessage =
                        _strings.Get(UiTextKey.SoftwareLaunchUnavailable);
                    break;
                default:
                    _lastErrorCode ??= "software.launch.not_started";
                    StatusMessage =
                        _strings.Get(UiTextKey.SoftwareLaunchFailed);
                    break;
            }
        }
        catch (OperationCanceledException exception)
            when (request.IsCancellationRequested)
        {
            StartAttempts.CompleteUnknown(launchId, exception);
            if (IsCurrent(generation, target, choice.Ordinal))
            {
                _wasCancelled = true;
                StatusMessage =
                    _strings.Get(UiTextKey.SoftwareLaunchCancelled);
            }
        }
        catch (Exception error)
        {
            RememberFailure(error);
            StartAttempts.CompleteUnknown(launchId, error);
            string errorCode = ErrorCode(error);
            _logger?.LogError(
                error,
                "SoftwareLaunchStartFailed ErrorCode={ErrorCode}",
                errorCode);
            if (IsCurrent(generation, target, choice.Ordinal))
            {
                _lastFailure = error;
                _lastErrorCode = errorCode;
                StatusMessage = FriendlyFailure(error);
            }
        }
        finally
        {
            lock (_requestSync)
            {
                if (ReferenceEquals(_requestCancellation, request))
                    _requestCancellation = null;
            }
            request.Dispose();
            IsStarting = false;
            _startGate.Release();
        }
    }

    public void RequestCancellation()
    {
        Exception? cancellationFailure = null;
        lock (_requestSync)
        {
            if (_isClosed)
                return;
            _isClosed = true;
            _entryBinding = null;
            _generation++;
            CancellationTokenSource? request = _requestCancellation;
            _requestCancellation = null;
            if (request is not null)
            {
                try
                {
                    request.Cancel();
                }
                catch (Exception error)
                {
                    cancellationFailure = error;
                }
            }
        }
        if (cancellationFailure is not null)
            RememberCancellationFailure(cancellationFailure);
        _wasCancelled = true;
        ClearChoicesAndAttempt(clearOutcome: false);
        StatusMessage = _strings.Get(UiTextKey.SoftwareLaunchCancelled);
        IsLoading = false;
        IsStarting = false;
        OnPropertyChanged(nameof(IsClosed));
        NotifyChoiceState();
    }

    private void ClearChoicesAndAttempt(bool clearOutcome = true)
    {
        // Clear the backing field before modifying the collection. A TwoWay
        // ComboBox may synchronously push null while the collection resets;
        // SetProperty then sees no transition and cannot cancel the newly
        // started request.
        _selectedChoice = null;
        _verifiedEntry = null;
        Choices.Clear();
        _launchId = Guid.Empty;
        _lastLaunchTuple = null;
        if (clearOutcome)
        {
            _wasStarted = false;
            _wasExisting = false;
        }
        OnPropertyChanged(nameof(SelectedChoice));
        NotifyChoiceState();
    }

    private void CancelActiveRequestForUiChange()
    {
        lock (_requestSync)
        {
            if (_isClosed)
                return;
            _generation++;
            _requestCancellation?.Cancel();
            _requestCancellation = null;
        }
    }

    private bool IsCurrentLoad(
        long generation,
        SoftwareLaunchTarget target,
        SoftwareLaunchEntryBinding? entryBinding) =>
        IsCurrent(generation, target)
        && ReferenceEquals(_entryBinding, entryBinding);

    private static bool IsValidEntryBinding(
        SoftwareLaunchEntryBinding binding,
        SoftwareLaunchTarget target) =>
        binding.Target is not null
        && binding.Target == target
        && binding.Ordinal >= 0
        && !string.IsNullOrEmpty(binding.SafeLabel);

    private SoftwareLaunchChoiceItem CreateChoiceItem(
        SoftwareLaunchChoice choice) =>
        new(
            choice.Ordinal,
            choice.SafeLabel,
            string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SoftwareLaunchChoiceNumberFormat),
                choice.Ordinal + 1,
                choice.SafeLabel));

    private static SoftwareLaunchChoice? FindExactChoice(
        IReadOnlyList<SoftwareLaunchChoice> choices,
        SoftwareLaunchEntryBinding binding)
    {
        SoftwareLaunchChoice? match = null;
        foreach (SoftwareLaunchChoice? choice in choices)
        {
            if (choice is null)
                return null;
            if (choice.Ordinal != binding.Ordinal)
                continue;
            if (match is not null)
                return null;
            match = choice;
        }
        return match is not null
            && StringComparer.Ordinal.Equals(
                match.SafeLabel,
                binding.SafeLabel)
            ? match
            : null;
    }

    private bool IsCurrent(
        long generation,
        SoftwareLaunchTarget target,
        int? ordinal = null)
    {
        return !_isClosed
            && generation == Volatile.Read(ref _generation)
            && _target == target
            && (ordinal is null
                || SelectedChoice?.Ordinal == ordinal);
    }

    private bool IsCurrentChoiceReference(
        SoftwareLaunchChoiceItem? choice) =>
        choice is not null
        && Choices.Any(item => ReferenceEquals(item, choice));

    private void RememberFailure(Exception error)
        => FailureHolders.Add(error);

    private void RememberCancellationFailure(Exception error)
    {
        RememberFailure(error);
        if (error is AggregateException aggregate)
        {
            foreach (Exception inner in aggregate.Flatten().InnerExceptions)
                RememberFailure(inner);
        }
    }

    internal void RememberDetachedFailure(Exception error)
        => RememberFailure(error);

    private string FriendlyFailure(Exception error) =>
        error is SoftwareLaunchException exception
            ? exception.Code switch
            {
                SoftwareLaunchErrorCode.NotFound
                    or SoftwareLaunchErrorCode.Inactive
                    or SoftwareLaunchErrorCode.IdentityMismatch
                    or SoftwareLaunchErrorCode.InvalidRequest
                    or SoftwareLaunchErrorCode.Unsupported =>
                    _strings.Get(UiTextKey.SoftwareLaunchUnavailable),
                SoftwareLaunchErrorCode.StaleMetadata
                    or SoftwareLaunchErrorCode.StaleLifecycle =>
                    _strings.Get(UiTextKey.SoftwareLaunchChanged),
                SoftwareLaunchErrorCode.NoLaunchConfig =>
                    _strings.Get(UiTextKey.SoftwareLaunchNoLaunchConfig),
                SoftwareLaunchErrorCode.InvalidManifest =>
                    _strings.Get(UiTextKey.SoftwareLaunchInvalidManifest),
                _ => _strings.Get(UiTextKey.SoftwareLaunchFailed)
            }
            : error is SoftwareImportException
                ? _strings.Get(UiTextKey.SoftwareLaunchFailed)
                : _strings.Get(UiTextKey.SoftwareLaunchUnknown);

    private static string ErrorCode(Exception error) => error switch
    {
        SoftwareLaunchException launch => launch.Code.ToString(),
        SoftwareImportException import => import.Code,
        _ => "software.launch.dialog_request_failed"
    };

    private void NotifyChoiceState()
    {
        OnPropertyChanged(nameof(VerifiedEntryText));
        OnPropertyChanged(nameof(VerifiedEntryVisibility));
        OnPropertyChanged(nameof(SelectedEntryText));
        OnPropertyChanged(nameof(HasChoices));
        OnPropertyChanged(nameof(ChoicesVisibility));
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(CanStart));
        StartCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
    }

    private void NotifyCommandState()
    {
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(CanSelect));
        OnPropertyChanged(nameof(CanStart));
        StartCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
    }

    private sealed record LaunchTuple(
        Guid AssetId,
        long MetadataVersion,
        long LifecycleVersion,
        int Ordinal);
}
