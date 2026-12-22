using Microsoft.Extensions.Logging.Abstractions;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Preferences;
using TraceFold.Media.Application.Software.Launch;
using TraceFold.Media.Desktop.Lifecycle;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Preferences;
using TraceFold.Media.Desktop.Services;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class UiPreferencesViewModelTests
{
    [Fact]
    public async Task Load_and_save_round_trip_typed_options()
    {
        var runtime = new UiPreferencesRuntime(new RecordingStore());
        var uiWrites = new UiWriteGate(new MediaOperationCoordinator());
        var viewModel = new UiPreferencesViewModel(
            runtime,
            Strings(),
            uiWrites);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.SelectedLanguage = viewModel.LanguageOptions.Single(
            option => option.Value == UiPreferencesLanguage.SimplifiedChinese);
        viewModel.SelectedAppearance = viewModel.AppearanceOptions.Single(
            option => option.Value == UiPreferencesAppearance.Dark);

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(
            UiPreferencesLanguage.SimplifiedChinese,
            runtime.Current.Language);
        Assert.Equal(
            UiPreferencesAppearance.Dark,
            runtime.Current.Appearance);
        Assert.Contains("下次启动", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Invalid_file_reports_fallback_without_losing_current_selection()
    {
        var runtime = new UiPreferencesRuntime(
            new RecordingStore
            {
                LoadState = UiPreferencesLoadState.Invalid
            });
        var viewModel = new UiPreferencesViewModel(
            runtime,
            Strings());

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            UiPreferencesLanguage.System,
            viewModel.SelectedLanguage?.Value);
        Assert.Equal(
            UiPreferencesAppearance.System,
            viewModel.SelectedAppearance?.Value);
        Assert.Contains("原文件未被覆盖", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Failed_save_reports_session_only_and_releases_the_gate()
    {
        var uiWrites = new UiWriteGate(new MediaOperationCoordinator());
        var runtime = new UiPreferencesRuntime(
            new RecordingStore { Persisted = false });
        var viewModel = new UiPreferencesViewModel(
            runtime,
            Strings(),
            uiWrites);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.SelectedLanguage = viewModel.LanguageOptions.Single(
            option => option.Value == UiPreferencesLanguage.SimplifiedChinese);
        viewModel.SelectedAppearance = viewModel.AppearanceOptions.Single(
            option => option.Value == UiPreferencesAppearance.Dark);

        await viewModel.SaveAsync(TestContext.Current.CancellationToken);

        Assert.Contains("保存失败", viewModel.StatusMessage);
        await using IMediaOperationLease write =
            uiWrites.Begin(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Missing_file_explicitly_reports_system_defaults()
    {
        var runtime = new UiPreferencesRuntime(new RecordingStore());
        var viewModel = new UiPreferencesViewModel(
            runtime,
            Strings());

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            UiPreferencesAppearance.System,
            viewModel.SelectedAppearance?.Value);
        Assert.Contains("系统默认值", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Shutdown_waits_for_an_inflight_preferences_save()
    {
        var operations = new MediaOperationCoordinator();
        var uiWrites = new UiWriteGate(operations);
        var store = new BlockingPreferencesStore();
        var runtime = new UiPreferencesRuntime(store);
        var viewModel = new UiPreferencesViewModel(
            runtime,
            Strings(),
            uiWrites);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.SelectedLanguage = viewModel.LanguageOptions.Single(
            option => option.Value == UiPreferencesLanguage.English);
        viewModel.SelectedAppearance = viewModel.AppearanceOptions.Single(
            option => option.Value == UiPreferencesAppearance.Dark);

        Task save = viewModel.SaveAsync(
            TestContext.Current.CancellationToken);
        await store.SaveStarted.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);
        var shutdown = new AppShutdownCoordinator(
            new NoopEditorRegistry(),
            operations,
            uiWrites,
            new NoopHostStopper(),
            NullLogger<AppShutdownCoordinator>.Instance,
            new SoftwareLaunchAdmissionCoordinator(
                new NoLaunchLedgerReader()),
            TimeSpan.FromSeconds(2));

        Task<bool> stop = shutdown.StopAsync(
            TestContext.Current.CancellationToken);

        Assert.False(stop.IsCompleted);
        await Assert.ThrowsAsync<MediaOperationRejectedException>(async () =>
        {
            await using IMediaOperationLease lease =
                uiWrites.Begin(TestContext.Current.CancellationToken);
            await Task.CompletedTask;
        });

        store.ReleaseSave();

        await save;
        Assert.True(await stop.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken));
    }

    private static InMemoryUiStringProvider Strings() =>
        new(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UiTextKey.LanguageSystem] = "跟随系统",
            [UiTextKey.LanguageChinese] = "简体中文",
            [UiTextKey.LanguageEnglish] = "English",
            [UiTextKey.AppearanceSystem] = "跟随系统",
            [UiTextKey.AppearanceLight] = "浅色",
            [UiTextKey.AppearanceDark] = "深色",
            [UiTextKey.Saved] = "界面设置已保存；语言将在下次启动时生效。",
            [UiTextKey.SessionOnly] = "保存失败。",
            [UiTextKey.MissingFallback] =
                "尚未找到界面设置文件，当前使用系统默认值。",
            [UiTextKey.InvalidFallback] =
                "界面设置文件无效，已使用系统默认值；原文件未被覆盖。",
            [UiTextKey.UnreadableFallback] = "无法读取界面设置文件。"
        });

    private sealed class RecordingStore : IUiPreferencesStore
    {
        public string FilePath => "ui-preferences.json";

        public UiPreferencesLoadState LoadState { get; init; } =
            UiPreferencesLoadState.Missing;

        public bool Persisted { get; init; } = true;

        public Task<UiPreferencesLoadResult> LoadAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult(new UiPreferencesLoadResult(
                new UiPreferencesDocument(
                    UiPreferencesSchema.Version,
                    UiPreferencesLanguage.System,
                    UiPreferencesAppearance.System,
                    new DateTimeOffset(
                        2026,
                        10,
                        25,
                        20,
                        0,
                        0,
                        TimeSpan.Zero)),
                LoadState,
                null,
                LoadState == UiPreferencesLoadState.Invalid
                    ? "ui_preferences.invalid"
                    : "ui_preferences.missing"));

        public Task<UiPreferencesSaveResult> SaveAsync(
            UiPreferencesDocument document,
            CancellationToken cancellationToken) =>
            Task.FromResult(new UiPreferencesSaveResult(
                Persisted,
                Persisted ? null : "ui_preferences.write_failed"));
    }

    private sealed class BlockingPreferencesStore : IUiPreferencesStore
    {
        private readonly TaskCompletionSource _saveStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<UiPreferencesSaveResult>
            _releaseSave =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string FilePath => "ui-preferences.json";

        public Task SaveStarted => _saveStarted.Task;

        public Task<UiPreferencesLoadResult> LoadAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult(new UiPreferencesLoadResult(
                new UiPreferencesDocument(
                    UiPreferencesSchema.Version,
                    UiPreferencesLanguage.System,
                    UiPreferencesAppearance.System,
                    new DateTimeOffset(
                        2026,
                        10,
                        25,
                        20,
                        0,
                        0,
                        TimeSpan.Zero)),
                UiPreferencesLoadState.Missing,
                null,
                "ui_preferences.missing"));

        public Task<UiPreferencesSaveResult> SaveAsync(
            UiPreferencesDocument document,
            CancellationToken cancellationToken)
        {
            _ = document;
            _ = cancellationToken;
            _saveStarted.TrySetResult();
            return _releaseSave.Task;
        }

        public void ReleaseSave() =>
            _releaseSave.TrySetResult(new UiPreferencesSaveResult(true, null));
    }

    private sealed class NoopEditorRegistry : IMetadataEditorRegistry
    {
        public void Register(IMetadataEditorFlushable editor) => _ = editor;

        public Task FlushAllAsync(CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class NoopHostStopper : IDesktopHostStopper
    {
        public Task StopAsync(CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class NoLaunchLedgerReader : ISoftwareLaunchLedgerReader
    {
        public Task<SoftwareLaunchLedgerRecord?> FindAsync(
            Guid launchId,
            CancellationToken cancellationToken)
        {
            _ = launchId;
            cancellationToken.ThrowIfCancellationRequested();
            throw new NotSupportedException();
        }

        public Task<SoftwareLaunchLedgerActivityObservation>
            ReadNonterminalAsync(
                SoftwareLaunchLedgerActivityQuery query,
                CancellationToken cancellationToken)
        {
            _ = query;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new SoftwareLaunchLedgerActivityObservation(true, []));
        }
    }
}
