using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Infrastructure.Settings;

namespace TraceFold.Media.Desktop.Pages;

public sealed record RefreshIntervalOption(string Label, int? Seconds)
{
    public override string ToString() => Label;
}

public sealed record SettingsErrorPresentation(
    string Code,
    string Field,
    string Message,
    string SourceMessage)
{
    public static SettingsErrorPresentation From(
        SettingsError error,
        IUiStringProvider strings)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(strings);
        return new(
            error.Code,
            error.Field,
            PresentMessage(error, strings),
            error.Message);
    }

    private static string PresentMessage(
        SettingsError error,
        IUiStringProvider strings)
    {
        if (StringComparer.Ordinal.Equals(error.Code, "directory.overlap"))
        {
            return strings.Get(UiTextKey.SettingsDirectoriesOverlap);
        }

        string? managedKey = error.Code switch
        {
            "directory.managed_scope" => UiTextKey.SettingsManagedScope,
            "directory.managed_identity_unknown" =>
                UiTextKey.SettingsManagedIdentityUnknown,
            "directory.managed_paths_mismatch" =>
                UiTextKey.SettingsManagedPathsMismatch,
            "directory.managed_lease_mismatch" =>
                UiTextKey.SettingsManagedLeaseMismatch,
            _ => null
        };
        if (managedKey is not null)
        {
            return strings.Get(managedKey);
        }

        string? key = error.Code switch
        {
            "directory.required" => UiTextKey.SettingsDirectoryRequiredFormat,
            "directory.not_absolute" =>
                UiTextKey.SettingsDirectoryNotAbsoluteFormat,
            "directory.not_found" => UiTextKey.SettingsDirectoryNotFoundFormat,
            "directory.not_writable" =>
                UiTextKey.SettingsDirectoryNotWritableFormat,
            _ => null
        };
        return key is null
            ? strings.Get(UiTextKey.SettingsValidationFailed)
            : string.Format(
                CultureInfo.CurrentCulture,
                strings.Get(key),
                PresentField(error.Field, strings));
    }

    private static string PresentField(
        string field,
        IUiStringProvider strings) =>
        field switch
        {
            "inbox" => strings.Get(UiTextKey.SettingsFieldInbox),
            "library" => strings.Get(UiTextKey.SettingsFieldLibrary),
            "work" => strings.Get(UiTextKey.SettingsFieldWork),
            _ => field
        };
}

public sealed partial class SettingsViewModel(
    IFolderPicker folderPicker,
    DirectorySettingsService settingsService,
    IStartupCoordinator startupCoordinator,
    IScanPreferencesService scanPreferencesService,
    IUiStringProvider strings,
    IProcessingDiagnosticsService? processingDiagnostics = null,
    IUiWriteGate? uiWrites = null) : ObservableObject
{
    private readonly IUiStringProvider _strings = strings;
    private readonly IUiWriteGate? _uiWrites = uiWrites;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private IReadOnlyList<RefreshIntervalOption>? _intervalOptions;
    private bool _hasLoaded;

    [ObservableProperty]
    public partial string InboxDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LibraryDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string WorkDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<SettingsErrorPresentation> Errors
    {
        get;
        set;
    } = [];

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool AutoScanEnabled { get; private set; }

    [ObservableProperty]
    public partial bool PageRefreshEnabled { get; private set; }

    [ObservableProperty]
    public partial RefreshIntervalOption? AutoScanIntervalPreset { get; set; }

    [ObservableProperty]
    public partial RefreshIntervalOption? PageRefreshIntervalPreset { get; set; }

    [ObservableProperty]
    public partial double AutoScanCustomIntervalSeconds { get; set; } =
        RefreshSchedule.DefaultIntervalSeconds;

    [ObservableProperty]
    public partial double PageRefreshCustomIntervalSeconds { get; set; } =
        RefreshSchedule.DefaultIntervalSeconds;

    [ObservableProperty]
    public partial string LastScanAtText { get; private set; } =
        strings.Get(UiTextKey.SettingsNotScanned);

    [ObservableProperty]
    public partial string LastScanSummary { get; private set; } =
        strings.Get(UiTextKey.SettingsNoScanResult);

    [ObservableProperty]
    public partial string ProcessingToolStatus { get; private set; } =
        strings.Get(UiTextKey.SettingsChecking);

    public IReadOnlyList<RefreshIntervalOption> RefreshIntervalOptions =>
        CreateIntervalOptions();

    public Visibility AutoScanCustomIntervalVisibility =>
        AutoScanIntervalPreset?.Seconds is null
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility PageRefreshCustomIntervalVisibility =>
        PageRefreshIntervalPreset?.Seconds is null
            ? Visibility.Visible
            : Visibility.Collapsed;

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await _loadGate.WaitAsync(cancellationToken);
        try
        {
            IsBusy = true;
            try
            {
                if (!_hasLoaded)
                {
                    LibraryFolders? saved;
                    try
                    {
                        saved = await settingsService.LoadAsync(cancellationToken);
                    }
                    catch (ManagedDirectorySettingsException exception)
                    {
                        PresentManagedSettingsError(
                            exception,
                            UiTextKey.SettingsLoadFailed);
                        return;
                    }

                    if (saved is not null)
                    {
                        InboxDirectory = saved.InboxDirectory;
                        LibraryDirectory = saved.LibraryDirectory;
                        WorkDirectory = saved.WorkDirectory;
                    }

                    _hasLoaded = true;
                }

                ScanPreferences preferences =
                    await scanPreferencesService.LoadAsync(cancellationToken);
                ApplyScanPreferences(preferences);
                if (processingDiagnostics is not null)
                {
                    ProcessingDiagnosticsDto diagnostic =
                        await processingDiagnostics.CheckAsync(cancellationToken);
                    ProcessingToolStatus = diagnostic.Available
                        ? string.Format(
                            CultureInfo.CurrentCulture,
                            _strings.Get(UiTextKey.SettingsToolAvailableFormat),
                            diagnostic.Version
                                ?? _strings.Get(UiTextKey.SettingsUnknownVersion))
                        : string.Format(
                            CultureInfo.CurrentCulture,
                            _strings.Get(UiTextKey.SettingsToolUnavailableFormat),
                            diagnostic.ErrorCode
                                ?? "processing.tool_unavailable");
                }
            }
            finally
            {
                IsBusy = false;
            }
        }
        finally
        {
            _loadGate.Release();
        }
    }

    [RelayCommand(CanExecute = nameof(CanInteract))]
    private async Task ChooseInboxAsync(CancellationToken cancellationToken)
    {
        await ChooseFolderAsync(
            _strings.Get(UiTextKey.SettingsChooseInboxDirectoryTitle),
            value => InboxDirectory = value,
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanInteract))]
    private async Task ChooseLibraryAsync(CancellationToken cancellationToken)
    {
        await ChooseFolderAsync(
            _strings.Get(UiTextKey.SettingsChooseLibraryDirectoryTitle),
            value => LibraryDirectory = value,
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanInteract))]
    private async Task ChooseWorkAsync(CancellationToken cancellationToken)
    {
        await ChooseFolderAsync(
            _strings.Get(UiTextKey.SettingsChooseWorkDirectoryTitle),
            value => WorkDirectory = value,
            cancellationToken);
    }

    [RelayCommand(CanExecute = nameof(CanInteract))]
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        StatusMessage = string.Empty;
        try
        {
            await using IMediaOperationLease? write =
                _uiWrites?.Begin(cancellationToken);
            try
            {
                DirectorySettingsResult result = await settingsService.SaveAsync(
                    new LibraryFolders(
                        InboxDirectory,
                        LibraryDirectory,
                        WorkDirectory),
                    cancellationToken);
                Errors =
                [
                    .. result.Errors.Select(
                        error => SettingsErrorPresentation.From(error, _strings))
                ];
                if (!result.Succeeded)
                {
                    StatusMessage = _strings.Get(UiTextKey.SettingsFixDirectories);
                    return;
                }

                await startupCoordinator.InitializeAsync(cancellationToken);
                StatusMessage = startupCoordinator.Current.State
                    == StartupState.Ready
                        ? _strings.Get(UiTextKey.SettingsSaved)
                        : _strings.Get(
                            UiTextKey.SettingsDirectoriesSavedStartupPending);
            }
            catch (ManagedDirectorySettingsException exception)
            {
                PresentManagedSettingsError(
                    exception,
                    UiTextKey.SettingsFixDirectories);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanInteract))]
    public Task SaveAutoScanAsync(
        bool enabled,
        CancellationToken cancellationToken) =>
        SaveScheduleAsync(
            enabled,
            PageRefreshEnabled,
            cancellationToken);

    public Task SavePageRefreshAsync(
        bool enabled,
        CancellationToken cancellationToken) =>
        SaveScheduleAsync(
            AutoScanEnabled,
            enabled,
            cancellationToken);

    public Task SaveRefreshIntervalsAsync(CancellationToken cancellationToken) =>
        SaveScheduleAsync(
            AutoScanEnabled,
            PageRefreshEnabled,
            cancellationToken);

    private async Task SaveScheduleAsync(
        bool autoScanEnabled,
        bool pageRefreshEnabled,
        CancellationToken cancellationToken)
    {
        RefreshSchedule schedule;
        try
        {
            schedule = new RefreshSchedule(
                autoScanEnabled,
                ResolveInterval(
                    AutoScanIntervalPreset,
                    AutoScanCustomIntervalSeconds,
                    _strings.Get(UiTextKey.SettingsAutoScanName)),
                pageRefreshEnabled,
                ResolveInterval(
                    PageRefreshIntervalPreset,
                    PageRefreshCustomIntervalSeconds,
                    _strings.Get(UiTextKey.SettingsPageRefreshName)));
        }
        catch (ArgumentOutOfRangeException)
        {
            StatusMessage = _strings.Get(UiTextKey.SettingsRefreshIntervalRange);
            return;
        }

        IsBusy = true;
        try
        {
            LibraryFolders? saved;
            try
            {
                saved = await settingsService.LoadAsync(cancellationToken);
            }
            catch (ManagedDirectorySettingsException exception)
            {
                PresentManagedSettingsError(
                    exception,
                    UiTextKey.SettingsLoadFailed);
                return;
            }

            if (saved is null)
            {
                SynchronizeAutoScanEnabled(AutoScanEnabled);
                SynchronizePageRefreshEnabled(PageRefreshEnabled);
                StatusMessage = _strings.Get(UiTextKey.SettingsSaveDirectoriesFirst);
                return;
            }

            await using IMediaOperationLease? write =
                _uiWrites?.Begin(cancellationToken);
            ScanPreferenceResult result =
                await scanPreferencesService.SaveScheduleAsync(
                    schedule,
                    cancellationToken);
            ApplyScanPreferences(result.Preferences);
            StatusMessage = result.Succeeded
                ? _strings.Get(UiTextKey.SettingsRefreshSaved)
                : result.ErrorCode == "settings.refresh_interval_out_of_range"
                    ? _strings.Get(UiTextKey.SettingsRefreshIntervalRange)
                    : _strings.Get(UiTextKey.SettingsRefreshSaveFailed);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanInteract() => !IsBusy;

    private void PresentManagedSettingsError(
        ManagedDirectorySettingsException exception,
        string statusKey)
    {
        Errors =
        [
            SettingsErrorPresentation.From(exception.Error, _strings)
        ];
        StatusMessage = _strings.Get(statusKey);
    }

    private async Task ChooseFolderAsync(
        string title,
        Action<string> applySelection,
        CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            string? selected =
                await folderPicker.PickFolderAsync(title, cancellationToken);
            if (selected is not null)
            {
                applySelection(selected);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnIsBusyChanged(bool value)
    {
        ChooseInboxCommand.NotifyCanExecuteChanged();
        ChooseLibraryCommand.NotifyCanExecuteChanged();
        ChooseWorkCommand.NotifyCanExecuteChanged();
        SaveCommand.NotifyCanExecuteChanged();
        SaveAutoScanCommand.NotifyCanExecuteChanged();
    }

    partial void OnAutoScanIntervalPresetChanged(RefreshIntervalOption? value)
    {
        _ = value;
        OnPropertyChanged(nameof(AutoScanCustomIntervalVisibility));
    }

    partial void OnPageRefreshIntervalPresetChanged(RefreshIntervalOption? value)
    {
        _ = value;
        OnPropertyChanged(nameof(PageRefreshCustomIntervalVisibility));
    }

    private void ApplyScanPreferences(ScanPreferences preferences)
    {
        SynchronizeAutoScanEnabled(preferences.AutoScanEnabled);
        SynchronizePageRefreshEnabled(preferences.PageRefreshEnabled);
        ApplyInterval(
            preferences.AutoScanIntervalSeconds,
            value => AutoScanIntervalPreset = value,
            value => AutoScanCustomIntervalSeconds = value);
        ApplyInterval(
            preferences.PageRefreshIntervalSeconds,
            value => PageRefreshIntervalPreset = value,
            value => PageRefreshCustomIntervalSeconds = value);
        LastScanAtText = preferences.LastScanAtUtc is DateTimeOffset completedAt
            ? string.Format(
                CultureInfo.CurrentCulture,
                _strings.Get(UiTextKey.SettingsLastScanFormat),
                completedAt.ToLocalTime().ToString(
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.CurrentCulture))
            : _strings.Get(UiTextKey.SettingsNotScanned);
        LastScanSummary = string.IsNullOrWhiteSpace(preferences.LastScanSummary)
            ? _strings.Get(UiTextKey.SettingsNoScanResult)
            : preferences.LastScanSummary;
    }

    private void SynchronizeAutoScanEnabled(bool enabled)
    {
        if (AutoScanEnabled == enabled)
        {
            OnPropertyChanged(nameof(AutoScanEnabled));
            return;
        }

        AutoScanEnabled = enabled;
    }

    private void SynchronizePageRefreshEnabled(bool enabled)
    {
        if (PageRefreshEnabled == enabled)
        {
            OnPropertyChanged(nameof(PageRefreshEnabled));
            return;
        }

        PageRefreshEnabled = enabled;
    }

    private int ResolveInterval(
        RefreshIntervalOption? option,
        double customSeconds,
        string settingName)
    {
        if (option?.Seconds is int seconds)
        {
            return seconds;
        }

        double rounded = Math.Round(customSeconds);
        if (!double.IsFinite(customSeconds)
            || Math.Abs(customSeconds - rounded) > 0.001
            || rounded < RefreshSchedule.MinimumIntervalSeconds
            || rounded > RefreshSchedule.MaximumIntervalSeconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(customSeconds),
                string.Format(
                    CultureInfo.CurrentCulture,
                    _strings.Get(UiTextKey.SettingsNamedIntervalRangeFormat),
                    settingName));
        }

        return (int)rounded;
    }

    private void ApplyInterval(
        int seconds,
        Action<RefreshIntervalOption> applyPreset,
        Action<double> applyCustom)
    {
        RefreshIntervalOption? preset = CreateIntervalOptions().FirstOrDefault(
            option => option.Seconds == seconds);
        if (preset is not null)
        {
            applyPreset(preset);
            applyCustom(seconds);
            return;
        }

        applyPreset(CreateIntervalOptions().First(option => option.Seconds is null));
        applyCustom(seconds);
    }

    private IReadOnlyList<RefreshIntervalOption> CreateIntervalOptions() =>
        _intervalOptions ??= Array.AsReadOnly(
            new[]
            {
                new RefreshIntervalOption(
                    _strings.Get(UiTextKey.SettingsIntervalFiveSeconds),
                    5),
                new RefreshIntervalOption(
                    _strings.Get(UiTextKey.SettingsIntervalTenSeconds),
                    10),
                new RefreshIntervalOption(
                    _strings.Get(UiTextKey.SettingsIntervalThirtySeconds),
                    30),
                new RefreshIntervalOption(
                    _strings.Get(UiTextKey.SettingsIntervalSixtySeconds),
                    60),
                new RefreshIntervalOption(
                    _strings.Get(UiTextKey.SettingsIntervalCustom),
                    null)
            });
}
