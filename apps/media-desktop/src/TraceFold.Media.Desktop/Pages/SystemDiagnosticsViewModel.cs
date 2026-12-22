using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Diagnostics;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;

namespace TraceFold.Media.Desktop.Pages;

public sealed class SystemDiagnosticsViewModel : ObservableObject
{
    private readonly ISystemDiagnosticsService _diagnostics;
    private readonly IDiagnosticSummaryFormatter _formatter;
    private readonly IDiagnosticClipboardService _clipboard;
    private readonly IRegisteredLogFolderService _logs;
    private readonly IUiStringProvider _strings;
    private readonly SystemDiagnosticsTextPresenter _text;
    private readonly object _runGate = new();
    private Task _activeRun = Task.CompletedTask;
    private CancellationTokenSource? _currentRun;
    private SystemDiagnosticsSnapshot? _snapshot;
    private bool _activationAttempted;
    private bool _isRunning;
    private IReadOnlyList<SystemDiagnosticGroupViewModel> _groups = [];
    private string _overallStatusText;
    private string _overallIconGlyph = "\uE946";
    private string _lastCheckedText;
    private string _runStatusText = string.Empty;
    private string _pageMessage = string.Empty;

    public SystemDiagnosticsViewModel(
        ISystemDiagnosticsService diagnostics,
        IDiagnosticSummaryFormatter formatter,
        IDiagnosticClipboardService clipboard,
        IRegisteredLogFolderService logs,
        IUiStringProvider strings)
    {
        ArgumentNullException.ThrowIfNull(strings);
        _diagnostics = diagnostics;
        _formatter = formatter;
        _clipboard = clipboard;
        _logs = logs;
        _strings = strings;
        _text = new SystemDiagnosticsTextPresenter(strings);
        _overallStatusText = strings.Get(UiTextKey.DiagnosticsNotChecked);
        _lastCheckedText = strings.Get(UiTextKey.DiagnosticsNotChecked);
        RefreshCommand = new AsyncRelayCommand(
            RefreshAsync,
            CanRefresh);
        CopySummaryCommand = new AsyncRelayCommand(
            CopySummaryAsync,
            CanCopySummary);
        ExecuteActionCommand =
            new AsyncRelayCommand<SystemDiagnosticActionViewModel>(
                ExecuteActionAsync,
                CanExecuteAction);
    }

    public event EventHandler<SystemDiagnosticActionTarget>?
        FolderSettingsNavigationRequested;

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand CopySummaryCommand { get; }

    public IAsyncRelayCommand<SystemDiagnosticActionViewModel>
        ExecuteActionCommand { get; }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                NotifyCommandStates();
            }
        }
    }

    public IReadOnlyList<SystemDiagnosticGroupViewModel> Groups
    {
        get => _groups;
        private set => SetProperty(ref _groups, value);
    }

    public string OverallStatusText
    {
        get => _overallStatusText;
        private set => SetProperty(ref _overallStatusText, value);
    }

    public string OverallIconGlyph
    {
        get => _overallIconGlyph;
        private set => SetProperty(ref _overallIconGlyph, value);
    }

    public string LastCheckedText
    {
        get => _lastCheckedText;
        private set => SetProperty(ref _lastCheckedText, value);
    }

    public string RunStatusText
    {
        get => _runStatusText;
        private set => SetProperty(ref _runStatusText, value);
    }

    public string PageMessage
    {
        get => _pageMessage;
        private set
        {
            if (SetProperty(ref _pageMessage, value))
            {
                OnPropertyChanged(nameof(HasPageMessage));
            }
        }
    }

    public bool HasPageMessage => !string.IsNullOrWhiteSpace(PageMessage);

    public Task ActivateAsync(CancellationToken cancellationToken)
    {
        lock (_runGate)
        {
            if (_activationAttempted)
            {
                return _activeRun;
            }

            _activationAttempted = true;
            return StartRunLocked(cancellationToken);
        }
    }

    public void CancelCurrentRun()
    {
        lock (_runGate)
        {
            _currentRun?.Cancel();
        }
    }

    private bool CanRefresh() => !IsRunning;

    private bool CanCopySummary() => !IsRunning && _snapshot is not null;

    private bool CanExecuteAction(SystemDiagnosticActionViewModel? action) =>
        !IsRunning && action is not null;

    private Task RefreshAsync(CancellationToken cancellationToken)
    {
        lock (_runGate)
        {
            return IsRunning
                ? _activeRun
                : StartRunLocked(cancellationToken);
        }
    }

    private Task StartRunLocked(CancellationToken cancellationToken)
    {
        var run = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        _currentRun = run;
        bool refreshing = _snapshot is not null;
        PageMessage = string.Empty;
        RunStatusText = _strings.Get(
            refreshing
                ? UiTextKey.DiagnosticsRechecking
                : UiTextKey.DiagnosticsChecking);
        IsRunning = true;
        Task task = CompleteRunAsync(run);
        _activeRun = task;
        return task;
    }

    private async Task CompleteRunAsync(CancellationTokenSource run)
    {
        try
        {
            SystemDiagnosticsSnapshot snapshot =
                await _diagnostics.CheckAsync(run.Token);
            IReadOnlyList<SystemDiagnosticGroupViewModel> groups =
                Project(snapshot);
            if (run.IsCancellationRequested)
            {
                return;
            }

            _snapshot = snapshot;
            Groups = groups;
            (OverallStatusText, OverallIconGlyph) =
                Presentation(snapshot.OverallSeverity);
            LastCheckedText =
                string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.DiagnosticsLastCheckedFormat),
                    snapshot.CompletedAtUtc.ToLocalTime().ToString(
                        "yyyy-MM-dd HH:mm:ss",
                        CultureInfo.CurrentCulture));
            PageMessage = string.Empty;
        }
        catch (OperationCanceledException)
        {
            // Cancellation intentionally preserves the last complete snapshot.
        }
        catch (Exception)
        {
            PageMessage = RunFailedText("diagnostics.run_failed");
        }
        finally
        {
            lock (_runGate)
            {
                if (ReferenceEquals(_currentRun, run))
                {
                    _currentRun = null;
                    RunStatusText = string.Empty;
                    IsRunning = false;
                }
            }

            run.Dispose();
        }
    }

    private async Task CopySummaryAsync(CancellationToken cancellationToken)
    {
        SystemDiagnosticsSnapshot? snapshot = _snapshot;
        if (snapshot is null || IsRunning)
        {
            return;
        }

        try
        {
            string summary = _formatter.Format(snapshot, TimeZoneInfo.Local);
            DiagnosticDesktopActionResult result = await _clipboard.CopyAsync(
                summary,
                cancellationToken);
            PageMessage = result.Succeeded
                ? _strings.Get(UiTextKey.DiagnosticsCopySucceeded)
                : result.ErrorCode ?? "diagnostics.clipboard.copy_failed";
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            PageMessage = "diagnostics.clipboard.copy_failed";
        }
    }

    private async Task ExecuteActionAsync(
        SystemDiagnosticActionViewModel? action,
        CancellationToken cancellationToken)
    {
        if (action is null || IsRunning)
        {
            return;
        }

        switch (action.Kind)
        {
            case SystemDiagnosticActionKind.NavigateToFolderSettings:
                FolderSettingsNavigationRequested?.Invoke(this, action.Target);
                break;
            case SystemDiagnosticActionKind.OpenRegisteredLogFolder:
                ApplyActionResult(await _logs.OpenAsync(cancellationToken));
                break;
            case SystemDiagnosticActionKind.CopyErrorCode:
                if (!string.IsNullOrWhiteSpace(action.ErrorCode))
                {
                    ApplyActionResult(await _clipboard.CopyAsync(
                        action.ErrorCode,
                        cancellationToken));
                }

                break;
            default:
                throw new InvalidOperationException(
                    "The diagnostic action kind is unsupported.");
        }
    }

    private void ApplyActionResult(DiagnosticDesktopActionResult result)
    {
        PageMessage = result.Succeeded
            ? string.Empty
            : result.ErrorCode ?? "diagnostics.action.failed";
    }

    private IReadOnlyList<SystemDiagnosticGroupViewModel> Project(
        SystemDiagnosticsSnapshot snapshot) =>
        snapshot.Items
            .GroupBy(item => item.Category)
            .OrderBy(group => group.Key)
            .Select(group =>
            {
                SystemDiagnosticItemViewModel[] items =
                [.. group
                    .OrderBy(item => SeverityOrder(item.Severity))
                    .ThenBy(item => item.Order)
                    .ThenBy(item => item.Id, StringComparer.Ordinal)
                    .Select(ProjectItem)];
                SystemDiagnosticSeverity severity =
                    items.Max(item => item.Severity);
                (string status, string icon) = Presentation(severity);
                return new SystemDiagnosticGroupViewModel(
                    group.Key,
                    CategoryTitle(group.Key),
                    severity,
                    status,
                    icon,
                    FormatAccessibleName(CategoryTitle(group.Key), status),
                    items);
            })
            .ToArray();

    private SystemDiagnosticItemViewModel ProjectItem(SystemDiagnosticItem item)
    {
        (string status, string icon) = Presentation(item.Severity);
        SystemDiagnosticFactViewModel[] facts =
        [.. item.Facts
            .OrderBy(fact => fact.Order)
            .ThenBy(fact => fact.Key, StringComparer.Ordinal)
            .Select(fact => new SystemDiagnosticFactViewModel(
                fact.Key,
                _text.FactLabel(item, fact),
                fact.Value,
                fact.Sensitivity))];
        SystemDiagnosticActionViewModel[] actions =
        [.. item.Actions.Select(action =>
        {
            var projected = new SystemDiagnosticActionViewModel(
                item.Id,
                action.Kind,
                action.Target,
                _text.ActionLabel(item, action),
                item.ErrorCode,
                ExecuteProjectedActionAsync,
                () => !IsRunning);
            return projected;
        })];
        return new SystemDiagnosticItemViewModel(
            item.Id,
            item.Severity,
            status,
            icon,
            FormatAccessibleName(_text.Title(item), status),
            _text.Title(item),
            _text.Conclusion(item),
            _text.Impact(item),
            _text.Guidance(item),
            item.ErrorCode,
            item.Severity != SystemDiagnosticSeverity.Healthy,
            facts,
            actions);
    }

    private Task ExecuteProjectedActionAsync(
        SystemDiagnosticActionViewModel action) =>
        ExecuteActionCommand.ExecuteAsync(action);

    private void NotifyCommandStates()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        CopySummaryCommand.NotifyCanExecuteChanged();
        ExecuteActionCommand.NotifyCanExecuteChanged();
        foreach (SystemDiagnosticActionViewModel action in Groups
                     .SelectMany(group => group.Items)
                     .SelectMany(item => item.Actions))
        {
            action.NotifyCanExecuteChanged();
        }
    }

    public void ReportUiBoundaryFailure() =>
        PageMessage = RunFailedText("diagnostics.run_failed");

    private static int SeverityOrder(SystemDiagnosticSeverity severity) =>
        severity switch
        {
            SystemDiagnosticSeverity.Unavailable => 0,
            SystemDiagnosticSeverity.Attention => 1,
            SystemDiagnosticSeverity.Healthy => 2,
            _ => throw new ArgumentOutOfRangeException(nameof(severity))
        };

    private (string Status, string Icon) Presentation(
        SystemDiagnosticSeverity severity) =>
        severity switch
        {
            SystemDiagnosticSeverity.Healthy => (
                _strings.Get(UiTextKey.DiagnosticsStatusHealthy),
                "\uE73E"),
            SystemDiagnosticSeverity.Attention => (
                _strings.Get(UiTextKey.DiagnosticsStatusAttention),
                "\uE7BA"),
            SystemDiagnosticSeverity.Unavailable => (
                _strings.Get(UiTextKey.DiagnosticsStatusUnavailable),
                "\uEA39"),
            _ => throw new ArgumentOutOfRangeException(nameof(severity))
        };

    private string CategoryTitle(SystemDiagnosticCategory category) =>
        category switch
        {
            SystemDiagnosticCategory.FoldersAndStorage =>
                _strings.Get(UiTextKey.DiagnosticsCategoryFolders),
            SystemDiagnosticCategory.Database =>
                _strings.Get(UiTextKey.DiagnosticsCategoryDatabase),
            SystemDiagnosticCategory.ProcessingTools =>
                _strings.Get(UiTextKey.DiagnosticsCategoryTools),
            SystemDiagnosticCategory.BackgroundWork =>
                _strings.Get(UiTextKey.DiagnosticsCategoryBackground),
            SystemDiagnosticCategory.RuntimeAndLogs =>
                _strings.Get(UiTextKey.DiagnosticsCategoryRuntime),
            _ => throw new ArgumentOutOfRangeException(nameof(category))
        };

    private string RunFailedText(string errorCode) =>
        string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.DiagnosticsRunFailedFormat),
            errorCode);

    private string FormatAccessibleName(string title, string status) =>
        string.Format(
            CultureInfo.CurrentCulture,
            _strings.Get(UiTextKey.DiagnosticsAccessibleNameFormat),
            title,
            status);
}

public sealed record SystemDiagnosticGroupViewModel(
    SystemDiagnosticCategory Category,
    string Title,
    SystemDiagnosticSeverity Severity,
    string StatusText,
    string IconGlyph,
    string AccessibleName,
    IReadOnlyList<SystemDiagnosticItemViewModel> Items)
{
    public string AutomationId => Category switch
    {
        SystemDiagnosticCategory.FoldersAndStorage => "DiagnosticsFoldersGroup",
        SystemDiagnosticCategory.Database => "DiagnosticsDatabaseGroup",
        SystemDiagnosticCategory.ProcessingTools => "DiagnosticsToolsGroup",
        SystemDiagnosticCategory.BackgroundWork => "DiagnosticsBackgroundGroup",
        SystemDiagnosticCategory.RuntimeAndLogs => "DiagnosticsRuntimeGroup",
        _ => throw new ArgumentOutOfRangeException(nameof(Category))
    };
}

public sealed record SystemDiagnosticItemViewModel(
    string Id,
    SystemDiagnosticSeverity Severity,
    string StatusText,
    string IconGlyph,
    string AccessibleName,
    string Title,
    string Conclusion,
    string? Impact,
    string? Guidance,
    string? ErrorCode,
    bool ShowDetails,
    IReadOnlyList<SystemDiagnosticFactViewModel> Facts,
    IReadOnlyList<SystemDiagnosticActionViewModel> Actions)
{
    public string AutomationId => $"DiagnosticItem-{Id}";

    public string ErrorCodeAutomationId => $"DiagnosticErrorCode-{Id}";

    public Visibility DetailsVisibility => ShowDetails
        ? Visibility.Visible
        : Visibility.Collapsed;
}

public sealed record SystemDiagnosticFactViewModel(
    string Key,
    string Label,
    string Value,
    SystemDiagnosticFactSensitivity Sensitivity);

public sealed class SystemDiagnosticActionViewModel
{
    internal SystemDiagnosticActionViewModel(
        string stableItemId,
        SystemDiagnosticActionKind kind,
        SystemDiagnosticActionTarget target,
        string label,
        string? errorCode,
        Func<SystemDiagnosticActionViewModel, Task> execute,
        Func<bool> canExecute)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stableItemId);
        Kind = kind;
        Target = target;
        Label = label;
        ErrorCode = errorCode;
        AutomationId = $"DiagnosticAction-{stableItemId}-{kind}";
        ExecuteCommand = new AsyncRelayCommand(
            () => execute(this),
            canExecute);
    }

    public SystemDiagnosticActionKind Kind { get; }

    public SystemDiagnosticActionTarget Target { get; }

    public string Label { get; }

    public string AutomationId { get; }

    public string AutomationName => Label;

    public IAsyncRelayCommand ExecuteCommand { get; }

    internal string? ErrorCode { get; }

    internal void NotifyCanExecuteChanged() =>
        ExecuteCommand.NotifyCanExecuteChanged();
}
