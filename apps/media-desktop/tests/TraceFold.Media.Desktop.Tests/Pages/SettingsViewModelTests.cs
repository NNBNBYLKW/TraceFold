using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Infrastructure.Settings;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class SettingsViewModelTests
{
    [Fact]
    public async Task Folder_commands_update_only_the_matching_property()
    {
        var viewModel = CreateViewModel(
            new QueueFolderPicker("C:\\picked-inbox", "C:\\picked-library", "C:\\picked-work"));

        await viewModel.ChooseInboxCommand.ExecuteAsync(null);
        Assert.Equal("C:\\picked-inbox", viewModel.InboxDirectory);
        Assert.Empty(viewModel.LibraryDirectory);
        Assert.Empty(viewModel.WorkDirectory);

        await viewModel.ChooseLibraryCommand.ExecuteAsync(null);
        Assert.Equal("C:\\picked-inbox", viewModel.InboxDirectory);
        Assert.Equal("C:\\picked-library", viewModel.LibraryDirectory);
        Assert.Empty(viewModel.WorkDirectory);

        await viewModel.ChooseWorkCommand.ExecuteAsync(null);
        Assert.Equal("C:\\picked-inbox", viewModel.InboxDirectory);
        Assert.Equal("C:\\picked-library", viewModel.LibraryDirectory);
        Assert.Equal("C:\\picked-work", viewModel.WorkDirectory);
    }

    [Fact]
    public async Task SaveCommand_exposes_validation_errors_without_success()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var store = new InMemorySettingsStore();
        var startup = new FakeStartupCoordinator();
        var viewModel = new SettingsViewModel(
            new QueueFolderPicker(),
            new DirectorySettingsService(new AlwaysWritableProbe(), store),
            startup,
            new FakeScanPreferencesService(ScanPreferences.Default),
            Strings())
        {
            InboxDirectory = Path.Combine(root, "shared"),
            LibraryDirectory = Path.Combine(root, "shared"),
            WorkDirectory = Path.Combine(root, "work")
        };
        await viewModel.SaveCommand.ExecuteAsync(null);

        SettingsErrorPresentation overlap = Assert.Single(viewModel.Errors);
        Assert.Equal("directory.overlap", overlap.Code);
        Assert.Equal(
            "The inbox, library and work directories cannot overlap.",
            overlap.Message);
        Assert.Equal(
            "待入库、正式库和工作目录不能相同或互相包含。",
            overlap.SourceMessage);
        Assert.NotEqual("Settings saved.", viewModel.StatusMessage);
        Assert.Null(store.Saved);
        Assert.Equal(0, startup.InitializeCallCount);
    }

    [Theory]
    [InlineData(
        "directory.required",
        "inbox",
        "Inbox folder must be selected.")]
    [InlineData(
        "directory.not_absolute",
        "library",
        "Library folder must use a valid absolute path.")]
    [InlineData(
        "directory.not_found",
        "work",
        "Work folder does not exist.")]
    [InlineData(
        "directory.not_writable",
        "inbox",
        "Inbox folder is not writable.")]
    [InlineData(
        "directory.unknown",
        "inbox",
        "The settings are invalid.")]
    [InlineData(
        "directory.managed_scope",
        "root",
        "Managed folders must use this space's fixed inbox, library and work locations.")]
    [InlineData(
        "directory.managed_identity_unknown",
        "library",
        "A managed space folder's physical identity could not be verified.")]
    [InlineData(
        "directory.managed_paths_mismatch",
        "database",
        "The managed space paths do not match the registered physical location.")]
    [InlineData(
        "directory.managed_lease_mismatch",
        "root",
        "The managed space lease does not match its registered physical location.")]
    public void Directory_error_codes_are_presented_in_the_active_language(
        string code,
        string field,
        string expected)
    {
        var source = new SettingsError(code, field, "后端原始消息");

        SettingsErrorPresentation presented =
            SettingsErrorPresentation.From(source, Strings());

        Assert.Equal(code, presented.Code);
        Assert.Equal(field, presented.Field);
        Assert.Equal(expected, presented.Message);
        Assert.Equal(source.Message, presented.SourceMessage);
    }

    [Fact]
    public async Task LoadAsync_projects_typed_managed_settings_failure()
    {
        var store = new ThrowingSettingsStore(new SettingsError(
            "directory.managed_scope",
            "root",
            "后端原始消息"));
        var startup = new FakeStartupCoordinator();
        var viewModel = new SettingsViewModel(
            new QueueFolderPicker(),
            new DirectorySettingsService(new AlwaysWritableProbe(), store),
            startup,
            new FakeScanPreferencesService(ScanPreferences.Default),
            Strings());

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        SettingsErrorPresentation error = Assert.Single(viewModel.Errors);
        Assert.Equal("directory.managed_scope", error.Code);
        Assert.Equal(
            "Managed folders must use this space's fixed inbox, library and work locations.",
            error.Message);
        Assert.Equal("后端原始消息", error.SourceMessage);
        Assert.Equal(
            "Failed to read settings. Check the local log.",
            viewModel.StatusMessage);
        Assert.Equal(1, store.LoadCalls);
        Assert.Equal(0, startup.InitializeCallCount);
    }

    [Fact]
    public async Task SaveCommand_projects_typed_managed_settings_failure_before_startup()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var store = new ThrowingSettingsStore(new SettingsError(
            "directory.managed_lease_mismatch",
            "root",
            "后端原始消息"));
        var startup = new FakeStartupCoordinator();
        var viewModel = new SettingsViewModel(
            new QueueFolderPicker(),
            new DirectorySettingsService(new AlwaysWritableProbe(), store),
            startup,
            new FakeScanPreferencesService(ScanPreferences.Default),
            Strings())
        {
            InboxDirectory = Path.Combine(root, "inbox"),
            LibraryDirectory = Path.Combine(root, "library"),
            WorkDirectory = Path.Combine(root, "work")
        };
        await viewModel.SaveCommand.ExecuteAsync(null);

        SettingsErrorPresentation error = Assert.Single(viewModel.Errors);
        Assert.Equal("directory.managed_lease_mismatch", error.Code);
        Assert.Equal(
            "The managed space lease does not match its registered physical location.",
            error.Message);
        Assert.Equal("后端原始消息", error.SourceMessage);
        Assert.Equal(
            "Correct the directory settings.",
            viewModel.StatusMessage);
        Assert.Equal(1, store.SaveCalls);
        Assert.Equal(0, startup.InitializeCallCount);
    }

    [Fact]
    public async Task SaveCommand_does_not_report_success_when_startup_revalidation_fails()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var store = new InMemorySettingsStore();
        var startup = new ThrowingStartupCoordinator(new SettingsError(
            "directory.managed_scope",
            "root",
            "后端原始消息"));
        var viewModel = new SettingsViewModel(
            new QueueFolderPicker(),
            new DirectorySettingsService(new AlwaysWritableProbe(), store),
            startup,
            new FakeScanPreferencesService(ScanPreferences.Default),
            Strings())
        {
            InboxDirectory = Path.Combine(root, "inbox"),
            LibraryDirectory = Path.Combine(root, "library"),
            WorkDirectory = Path.Combine(root, "work")
        };

        await viewModel.SaveCommand.ExecuteAsync(null);

        SettingsErrorPresentation error = Assert.Single(viewModel.Errors);
        Assert.Equal("directory.managed_scope", error.Code);
        Assert.Equal("后端原始消息", error.SourceMessage);
        Assert.Equal(
            "Correct the directory settings.",
            viewModel.StatusMessage);
        Assert.NotEqual("Settings saved.", viewModel.StatusMessage);
        Assert.Equal(1, startup.InitializeCallCount);
    }

    [Theory]
    [InlineData(StartupState.SetupRequired)]
    [InlineData(StartupState.Failed)]
    public async Task SaveCommand_reports_saved_directories_when_startup_is_not_ready(
        StartupState finalState)
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            Guid.NewGuid().ToString("N"));
        var store = new InMemorySettingsStore();
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(
            finalState,
            string.Empty,
            []));
        var viewModel = new SettingsViewModel(
            new QueueFolderPicker(),
            new DirectorySettingsService(
                new AlwaysWritableProbe(),
                store),
            startup,
            new FakeScanPreferencesService(ScanPreferences.Default),
            Strings())
        {
            InboxDirectory = Path.Combine(root, "inbox"),
            LibraryDirectory = Path.Combine(root, "library"),
            WorkDirectory = Path.Combine(root, "work")
        };

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(
            "Directories saved, but initialization is not ready. "
            + "Review the startup status.",
            viewModel.StatusMessage);
        Assert.Empty(viewModel.Errors);
        Assert.NotNull(store.Saved);
        Assert.Equal(1, startup.InitializeCallCount);
    }

    [Fact]
    public async Task Schedule_save_projects_typed_load_failure_and_does_not_write()
    {
        var store = new ThrowingSettingsStore(new SettingsError(
            "directory.managed_identity_unknown",
            "library",
            "后端原始消息"));
        var preferences = new FakeScanPreferencesService(ScanPreferences.Default);
        var viewModel = new SettingsViewModel(
            new QueueFolderPicker(),
            new DirectorySettingsService(new AlwaysWritableProbe(), store),
            new FakeStartupCoordinator(),
            preferences,
            Strings());

        await viewModel.SaveAutoScanCommand.ExecuteAsync(true);

        SettingsErrorPresentation error = Assert.Single(viewModel.Errors);
        Assert.Equal("directory.managed_identity_unknown", error.Code);
        Assert.Equal(
            "A managed space folder's physical identity could not be verified.",
            error.Message);
        Assert.Equal("后端原始消息", error.SourceMessage);
        Assert.Equal(
            "Failed to read settings. Check the local log.",
            viewModel.StatusMessage);
        Assert.Equal(0, preferences.SaveCallCount);
    }

    [Fact]
    public async Task SaveCommand_saves_valid_folders_and_rechecks_startup()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var store = new InMemorySettingsStore();
        var startup = new FakeStartupCoordinator();
        var viewModel = new SettingsViewModel(
            new QueueFolderPicker(),
            new DirectorySettingsService(new AlwaysWritableProbe(), store),
            startup,
            new FakeScanPreferencesService(ScanPreferences.Default),
            Strings())
        {
            InboxDirectory = Path.Combine(root, "inbox"),
            LibraryDirectory = Path.Combine(root, "library"),
            WorkDirectory = Path.Combine(root, "work")
        };
        startup.Publish(new StartupStatus(
            StartupState.Ready,
            string.Empty,
            []));

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Settings saved.", viewModel.StatusMessage);
        Assert.Empty(viewModel.Errors);
        Assert.NotNull(store.Saved);
        Assert.Equal(1, startup.InitializeCallCount);
    }

    [Fact]
    public async Task LoadAsync_populates_all_saved_folder_paths()
    {
        var saved = new LibraryFolders(
            "C:\\saved-inbox",
            "C:\\saved-library",
            "C:\\saved-work");
        var store = new InMemorySettingsStore();
        await store.SaveAsync(saved, CancellationToken.None);
        var viewModel = new SettingsViewModel(
            new QueueFolderPicker(),
            new DirectorySettingsService(new AlwaysWritableProbe(), store),
            new FakeStartupCoordinator(),
            new FakeScanPreferencesService(ScanPreferences.Default),
            Strings());

        await viewModel.LoadAsync(CancellationToken.None);

        Assert.Equal(saved.InboxDirectory, viewModel.InboxDirectory);
        Assert.Equal(saved.LibraryDirectory, viewModel.LibraryDirectory);
        Assert.Equal(saved.WorkDirectory, viewModel.WorkDirectory);
    }

    [Fact]
    public async Task LoadAsync_shows_auto_scan_off_and_last_result()
    {
        DateTimeOffset instant = new(2026, 8, 22, 8, 30, 0, TimeSpan.Zero);
        var preferences = new FakeScanPreferencesService(
            new ScanPreferences(
                new RefreshSchedule(false, 5, false, 5),
                instant,
                "扫描完成：发现 2 个文件，新增 1 项。"));
        SettingsViewModel viewModel = CreateViewModel(
            new QueueFolderPicker(),
            preferences);

        await viewModel.LoadAsync(CancellationToken.None);

        Assert.False(viewModel.AutoScanEnabled);
        Assert.False(viewModel.PageRefreshEnabled);
        Assert.Equal(5, viewModel.AutoScanIntervalPreset!.Seconds.GetValueOrDefault());
        Assert.Equal(5, viewModel.PageRefreshIntervalPreset!.Seconds.GetValueOrDefault());
        Assert.Contains("扫描完成", viewModel.LastScanSummary);
        Assert.NotEqual("Not scanned yet", viewModel.LastScanAtText);
    }

    [Fact]
    public async Task LoadAsync_refreshes_scan_result_on_each_page_activation()
    {
        var preferences = new FakeScanPreferencesService(ScanPreferences.Default);
        SettingsViewModel viewModel = CreateViewModel(
            new QueueFolderPicker(),
            preferences);
        await viewModel.LoadAsync(CancellationToken.None);
        preferences.Current = new ScanPreferences(
            new RefreshSchedule(true, 30, true, 10),
            new DateTimeOffset(2026, 8, 22, 9, 30, 0, TimeSpan.Zero),
            "扫描完成：新增 3 项。");

        await viewModel.LoadAsync(CancellationToken.None);

        Assert.True(viewModel.AutoScanEnabled);
        Assert.True(viewModel.PageRefreshEnabled);
        Assert.Equal(30, viewModel.AutoScanIntervalPreset!.Seconds.GetValueOrDefault());
        Assert.Equal(10, viewModel.PageRefreshIntervalPreset!.Seconds.GetValueOrDefault());
        Assert.Contains("新增 3 项", viewModel.LastScanSummary);
    }

    [Fact]
    public async Task Page_refresh_and_custom_intervals_are_saved_independently()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var store = new InMemorySettingsStore();
        await store.SaveAsync(
            new LibraryFolders(
                Path.Combine(root, "inbox"),
                Path.Combine(root, "library"),
                Path.Combine(root, "work")),
            CancellationToken.None);
        var preferences = new FakeScanPreferencesService(ScanPreferences.Default);
        var viewModel = new SettingsViewModel(
            new QueueFolderPicker(),
            new DirectorySettingsService(new AlwaysWritableProbe(), store),
            new FakeStartupCoordinator(),
            preferences,
            Strings());
        await viewModel.LoadAsync(CancellationToken.None);
        viewModel.PageRefreshIntervalPreset = viewModel.RefreshIntervalOptions
            .Single(option => option.Seconds is null);
        viewModel.PageRefreshCustomIntervalSeconds = 45;
        viewModel.AutoScanIntervalPreset = viewModel.RefreshIntervalOptions
            .Single(option => option.Seconds == 30);

        await viewModel.SavePageRefreshAsync(true, CancellationToken.None);

        Assert.False(preferences.Current.AutoScanEnabled);
        Assert.Equal(30, preferences.Current.AutoScanIntervalSeconds);
        Assert.True(preferences.Current.PageRefreshEnabled);
        Assert.Equal(45, preferences.Current.PageRefreshIntervalSeconds);
        Assert.Equal("Refresh settings saved.", viewModel.StatusMessage);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(301)]
    public async Task Custom_interval_outside_the_supported_range_is_rejected(
        double invalidSeconds)
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var store = new InMemorySettingsStore();
        await store.SaveAsync(
            new LibraryFolders(
                Path.Combine(root, "inbox"),
                Path.Combine(root, "library"),
                Path.Combine(root, "work")),
            CancellationToken.None);
        var preferences = new FakeScanPreferencesService(ScanPreferences.Default);
        var viewModel = new SettingsViewModel(
            new QueueFolderPicker(),
            new DirectorySettingsService(new AlwaysWritableProbe(), store),
            new FakeStartupCoordinator(),
            preferences,
            Strings());
        await viewModel.LoadAsync(CancellationToken.None);
        viewModel.AutoScanIntervalPreset = viewModel.RefreshIntervalOptions
            .Single(option => option.Seconds is null);
        viewModel.AutoScanCustomIntervalSeconds = invalidSeconds;

        await viewModel.SaveRefreshIntervalsAsync(CancellationToken.None);

        Assert.Equal(
            "The refresh interval must be an integer from 5 to 300 seconds.",
            viewModel.StatusMessage);
        Assert.Equal(0, preferences.SaveCallCount);
    }

    [Fact]
    public async Task Auto_scan_change_is_reverted_until_directories_are_saved()
    {
        var preferences = new FakeScanPreferencesService(ScanPreferences.Default);
        SettingsViewModel viewModel = CreateViewModel(
            new QueueFolderPicker(),
            preferences);
        var changedProperties = new List<string?>();
        viewModel.PropertyChanged += (_, args) =>
            changedProperties.Add(args.PropertyName);

        await viewModel.SaveAutoScanAsync(true, CancellationToken.None);

        Assert.False(viewModel.AutoScanEnabled);
        Assert.Equal(0, preferences.SaveCallCount);
        Assert.Equal(
            "Save the three working folders first.",
            viewModel.StatusMessage);
        Assert.Contains(nameof(SettingsViewModel.AutoScanEnabled), changedProperties);
    }

    [Fact]
    public async Task Auto_scan_change_is_persisted_after_directories_are_saved()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var store = new InMemorySettingsStore();
        await store.SaveAsync(
            new LibraryFolders(
                Path.Combine(root, "inbox"),
                Path.Combine(root, "library"),
                Path.Combine(root, "work")),
            CancellationToken.None);
        var preferences = new FakeScanPreferencesService(ScanPreferences.Default);
        var viewModel = new SettingsViewModel(
            new QueueFolderPicker(),
            new DirectorySettingsService(new AlwaysWritableProbe(), store),
            new FakeStartupCoordinator(),
            preferences,
            Strings());

        await viewModel.SaveAutoScanAsync(true, CancellationToken.None);

        Assert.True(viewModel.AutoScanEnabled);
        Assert.Equal(1, preferences.SaveCallCount);
    }

    [Fact]
    public void Busy_state_disables_folder_and_save_commands()
    {
        var viewModel = CreateViewModel(new QueueFolderPicker());

        viewModel.IsBusy = true;

        Assert.False(viewModel.ChooseInboxCommand.CanExecute(null));
        Assert.False(viewModel.ChooseLibraryCommand.CanExecute(null));
        Assert.False(viewModel.ChooseWorkCommand.CanExecute(null));
        Assert.False(viewModel.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task LoadAsync_shows_stable_processing_tool_diagnostic()
    {
        var viewModel = new SettingsViewModel(
            new QueueFolderPicker(),
            new DirectorySettingsService(
                new AlwaysWritableProbe(),
                new InMemorySettingsStore()),
            new FakeStartupCoordinator(),
            new FakeScanPreferencesService(ScanPreferences.Default),
            Strings(),
            new FakeProcessingDiagnostics(
                new ProcessingDiagnosticsDto(
                    false,
                    null,
                    "processing.tool_missing")));

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            "Unavailable: processing.tool_missing",
            viewModel.ProcessingToolStatus);
    }

    private static SettingsViewModel CreateViewModel(
        IFolderPicker picker,
        IScanPreferencesService? preferences = null) =>
        new(
            picker,
            new DirectorySettingsService(
                new AlwaysWritableProbe(),
                new InMemorySettingsStore()),
            new FakeStartupCoordinator(),
            preferences ?? new FakeScanPreferencesService(ScanPreferences.Default),
            Strings());

    private static IUiStringProvider Strings() =>
        new InMemoryUiStringProvider(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [UiTextKey.SettingsNotScanned] = "Not scanned yet",
                [UiTextKey.SettingsNoScanResult] = "No scan result yet.",
                [UiTextKey.SettingsChecking] = "Checking...",
                [UiTextKey.SettingsToolAvailableFormat] = "Available: {0}",
                [UiTextKey.SettingsUnknownVersion] = "Unknown version",
                [UiTextKey.SettingsToolUnavailableFormat] = "Unavailable: {0}",
                [UiTextKey.SettingsChooseInboxDirectoryTitle] =
                    "Select inbox folder",
                [UiTextKey.SettingsChooseLibraryDirectoryTitle] =
                    "Select library folder",
                [UiTextKey.SettingsChooseWorkDirectoryTitle] =
                    "Select work folder",
                [UiTextKey.SettingsFixDirectories] =
                    "Correct the directory settings.",
                [UiTextKey.SettingsSaved] = "Settings saved.",
                [UiTextKey.SettingsDirectoriesSavedStartupPending] =
                    "Directories saved, but initialization is not ready. "
                    + "Review the startup status.",
                [UiTextKey.SettingsLoadFailed] =
                    "Failed to read settings. Check the local log.",
                [UiTextKey.SettingsAutoScanName] = "Inbox scanning",
                [UiTextKey.SettingsPageRefreshName] = "Page refresh",
                [UiTextKey.SettingsRefreshIntervalRange] =
                    "The refresh interval must be an integer from 5 to 300 seconds.",
                [UiTextKey.SettingsSaveDirectoriesFirst] =
                    "Save the three working folders first.",
                [UiTextKey.SettingsRefreshSaved] = "Refresh settings saved.",
                [UiTextKey.SettingsRefreshSaveFailed] =
                    "Refresh settings could not be saved.",
                [UiTextKey.SettingsLastScanFormat] = "Last scan: {0}",
                [UiTextKey.SettingsNamedIntervalRangeFormat] =
                    "{0} interval must be an integer from 5 to 300 seconds.",
                [UiTextKey.SettingsIntervalFiveSeconds] = "5 seconds",
                [UiTextKey.SettingsIntervalTenSeconds] = "10 seconds",
                [UiTextKey.SettingsIntervalThirtySeconds] = "30 seconds",
                [UiTextKey.SettingsIntervalSixtySeconds] = "60 seconds",
                [UiTextKey.SettingsIntervalCustom] = "Custom",
                [UiTextKey.SettingsFieldInbox] = "Inbox folder",
                [UiTextKey.SettingsFieldLibrary] = "Library folder",
                [UiTextKey.SettingsFieldWork] = "Work folder",
                [UiTextKey.SettingsDirectoryRequiredFormat] =
                    "{0} must be selected.",
                [UiTextKey.SettingsDirectoryNotAbsoluteFormat] =
                    "{0} must use a valid absolute path.",
                [UiTextKey.SettingsDirectoryNotFoundFormat] =
                    "{0} does not exist.",
                [UiTextKey.SettingsDirectoryNotWritableFormat] =
                    "{0} is not writable.",
                [UiTextKey.SettingsDirectoriesOverlap] =
                    "The inbox, library and work directories cannot overlap.",
                [UiTextKey.SettingsValidationFailed] =
                    "The settings are invalid.",
                [UiTextKey.SettingsManagedScope] =
                    "Managed folders must use this space's fixed inbox, library and work locations.",
                [UiTextKey.SettingsManagedIdentityUnknown] =
                    "A managed space folder's physical identity could not be verified.",
                [UiTextKey.SettingsManagedPathsMismatch] =
                    "The managed space paths do not match the registered physical location.",
                [UiTextKey.SettingsManagedLeaseMismatch] =
                    "The managed space lease does not match its registered physical location."
            });

    private sealed class FakeScanPreferencesService(ScanPreferences preferences)
        : IScanPreferencesService
    {
        private ScanPreferences _preferences = preferences;

        public int SaveCallCount { get; private set; }

        public ScanPreferences Current
        {
            get => _preferences;
            set => _preferences = value;
        }

        public Task<ScanPreferences> LoadAsync(CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            return Task.FromResult(_preferences);
        }

        public Task<ScanPreferenceResult> SaveScheduleAsync(
            RefreshSchedule schedule,
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            SaveCallCount++;
            _preferences = _preferences with { Schedule = schedule };
            return Task.FromResult(new ScanPreferenceResult(
                true,
                _preferences,
                null));
        }
    }

    private sealed class ThrowingSettingsStore(SettingsError error)
        : IDirectorySettingsStore
    {
        public int LoadCalls { get; private set; }

        public int SaveCalls { get; private set; }

        public Task<LibraryFolders?> LoadAsync(
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            LoadCalls++;
            return Task.FromException<LibraryFolders?>(
                new ManagedDirectorySettingsException(error));
        }

        public Task SaveAsync(
            LibraryFolders folders,
            CancellationToken cancellationToken)
        {
            _ = folders;
            _ = cancellationToken;
            SaveCalls++;
            return Task.FromException(
                new ManagedDirectorySettingsException(error));
        }
    }

    private sealed class ThrowingStartupCoordinator(SettingsError error)
        : IStartupCoordinator
    {
        public StartupStatus Current { get; private set; } = new(
            StartupState.Initializing,
            string.Empty,
            []);

        public int InitializeCallCount { get; private set; }

        public event EventHandler<StartupStatus>? StatusChanged;

        public Task InitializeAsync(CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            InitializeCallCount++;
            return Task.FromException(
                new ManagedDirectorySettingsException(error));
        }

        public void Publish(StartupStatus status)
        {
            Current = status;
            StatusChanged?.Invoke(this, status);
        }
    }

    private sealed class FakeProcessingDiagnostics(
        ProcessingDiagnosticsDto result) : IProcessingDiagnosticsService
    {
        public Task<ProcessingDiagnosticsDto> CheckAsync(
            CancellationToken cancellationToken) => Task.FromResult(result);
    }
}
