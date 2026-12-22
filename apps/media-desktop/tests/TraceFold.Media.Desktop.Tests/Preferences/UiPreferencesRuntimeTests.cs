using TraceFold.Media.Application.Preferences;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Desktop.Preferences;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Preferences;

public sealed class UiPreferencesRuntimeTests
{
    [Fact]
    public async Task Failed_persistence_keeps_the_session_appearance_and_reports_it()
    {
        var store = new RecordingStore
        {
            SaveResult = new UiPreferencesSaveResult(
                false,
                "ui_preferences.write_failed")
        };
        var runtime = new UiPreferencesRuntime(
            store,
            new FixedTimeProvider(
                new DateTimeOffset(2026, 10, 25, 20, 0, 0, TimeSpan.Zero)));
        string? applied = null;
        runtime.AppearanceChanged += value => applied = value;

        UiPreferencesApplyResult result = await runtime.SaveAsync(
            UiPreferencesLanguage.English,
            UiPreferencesAppearance.Dark,
            TestContext.Current.CancellationToken);

        Assert.True(result.SessionApplied);
        Assert.False(result.Persisted);
        Assert.Equal("ui_preferences.write_failed", result.ErrorCode);
        Assert.Equal(UiPreferencesLanguage.English, runtime.Current.Language);
        Assert.Equal(UiPreferencesAppearance.Dark, runtime.Current.Appearance);
        Assert.Equal(UiPreferencesAppearance.Dark, applied);
    }

    [Fact]
    public async Task Successful_save_persists_the_same_session_document()
    {
        var store = new RecordingStore();
        var runtime = new UiPreferencesRuntime(store);

        UiPreferencesApplyResult result = await runtime.SaveAsync(
            UiPreferencesLanguage.SimplifiedChinese,
            UiPreferencesAppearance.Light,
            TestContext.Current.CancellationToken);

        Assert.True(result.SessionApplied);
        Assert.True(result.Persisted);
        Assert.Equal(runtime.Current, store.Saved);
    }

    [Fact]
    public async Task Reading_settings_preserve_language_and_appearance()
    {
        var store = new RecordingStore();
        var runtime = new UiPreferencesRuntime(store);
        await runtime.SaveAsync(
            UiPreferencesLanguage.SimplifiedChinese,
            UiPreferencesAppearance.Dark,
            TestContext.Current.CancellationToken);

        UiPreferencesApplyResult result =
            await runtime.SaveReadingSettingsAsync(
                22,
                UiPreferencesReadingColorScheme.Paper,
                TestContext.Current.CancellationToken);

        Assert.True(result.SessionApplied);
        Assert.True(result.Persisted);
        Assert.Equal(
            UiPreferencesLanguage.SimplifiedChinese,
            runtime.Current.Language);
        Assert.Equal(
            UiPreferencesAppearance.Dark,
            runtime.Current.Appearance);
        Assert.Equal(
            new UiPreferencesReadingSettings(
                22,
                UiPreferencesReadingColorScheme.Paper),
            runtime.Current.ReadingSettings);

        await runtime.SaveAsync(
            UiPreferencesLanguage.English,
            UiPreferencesAppearance.Light,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            new UiPreferencesReadingSettings(
                22,
                UiPreferencesReadingColorScheme.Paper),
            runtime.Current.ReadingSettings);
        Assert.Equal(runtime.Current, store.Saved);
    }

    [Fact]
    public async Task Concurrent_saves_merge_against_the_latest_document()
    {
        var store = new RecordingStore
        {
            SaveRelease = new(
                TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var runtime = new UiPreferencesRuntime(store);

        Task<UiPreferencesApplyResult> appearance = runtime.SaveAsync(
            UiPreferencesLanguage.English,
            UiPreferencesAppearance.Dark,
            TestContext.Current.CancellationToken);
        await store.SaveStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task<UiPreferencesApplyResult> reading =
            runtime.SaveReadingSettingsAsync(
                20,
                UiPreferencesReadingColorScheme.Dark,
                TestContext.Current.CancellationToken);
        store.SaveRelease.SetResult();

        await Task.WhenAll(appearance, reading);

        Assert.Equal(2, store.SaveCount);
        Assert.Equal(UiPreferencesLanguage.English, store.Saved!.Language);
        Assert.Equal(
            UiPreferencesAppearance.Dark,
            store.Saved.Appearance);
        Assert.Equal(
            new UiPreferencesReadingSettings(
                20,
                UiPreferencesReadingColorScheme.Dark),
            store.Saved.ReadingSettings);
    }

    [Fact]
    public async Task Failed_reading_settings_save_keeps_the_session_effect()
    {
        var store = new RecordingStore
        {
            SaveResult = new UiPreferencesSaveResult(
                false,
                "ui_preferences.write_failed")
        };
        var runtime = new UiPreferencesRuntime(store);

        UiPreferencesApplyResult result =
            await runtime.SaveReadingSettingsAsync(
                24,
                UiPreferencesReadingColorScheme.White,
                TestContext.Current.CancellationToken);

        Assert.True(result.SessionApplied);
        Assert.False(result.Persisted);
        Assert.Equal(
            new UiPreferencesReadingSettings(
                24,
                UiPreferencesReadingColorScheme.White),
            runtime.Current.ReadingSettings);
    }

    [Fact]
    public async Task Session_only_reading_settings_never_claim_disk_persistence()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-session-preferences-" + Guid.NewGuid().ToString("N"));
        var paths = new AppDataPaths(
            root,
            Path.Combine(root, "media-desktop.db"),
            Path.Combine(root, "logs"),
            Path.Combine(root, "work"));
        UiPreferencesStartupState startup = UiPreferencesStartup.LoadInMemory(
            paths,
            _ => { });

        UiPreferencesApplyResult result =
            await startup.Runtime.SaveReadingSettingsAsync(
                20,
                UiPreferencesReadingColorScheme.Paper,
                TestContext.Current.CancellationToken);

        Assert.True(result.SessionApplied);
        Assert.False(result.Persisted);
        Assert.Equal("ui_preferences.session_only", result.ErrorCode);
        Assert.False(File.Exists(Path.Combine(
            root,
            UiPreferencesContract.RelativeFileName)));
    }

    [Fact]
    public async Task Repeated_load_keeps_a_session_appearance_after_save_failure()
    {
        var store = new RecordingStore
        {
            SaveResult = new UiPreferencesSaveResult(
                false,
                "ui_preferences.write_failed")
        };
        var runtime = new UiPreferencesRuntime(store);
        await runtime.LoadAsync(TestContext.Current.CancellationToken);
        await runtime.SaveAsync(
            UiPreferencesLanguage.English,
            UiPreferencesAppearance.Dark,
            TestContext.Current.CancellationToken);

        store.LoadLanguage = UiPreferencesLanguage.System;
        store.LoadAppearance = UiPreferencesAppearance.System;
        await runtime.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UiPreferencesLanguage.English, runtime.Current.Language);
        Assert.Equal(UiPreferencesAppearance.Dark, runtime.Current.Appearance);
    }

    [Fact]
    public async Task Invalid_loaded_file_blocks_persistence_but_applies_session()
    {
        var store = new RecordingStore
        {
            LoadState = UiPreferencesLoadState.Invalid
        };
        var runtime = new UiPreferencesRuntime(store);
        await runtime.LoadAsync(TestContext.Current.CancellationToken);

        UiPreferencesApplyResult result = await runtime.SaveAsync(
            UiPreferencesLanguage.English,
            UiPreferencesAppearance.Dark,
            TestContext.Current.CancellationToken);

        Assert.True(result.SessionApplied);
        Assert.False(result.Persisted);
        Assert.Equal("ui_preferences.overwrite_refused", result.ErrorCode);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public async Task Unreadable_loaded_file_blocks_persistence_but_applies_session()
    {
        var store = new RecordingStore
        {
            LoadState = UiPreferencesLoadState.Unreadable
        };
        var runtime = new UiPreferencesRuntime(store);
        await runtime.LoadAsync(TestContext.Current.CancellationToken);

        UiPreferencesApplyResult result = await runtime.SaveAsync(
            UiPreferencesLanguage.English,
            UiPreferencesAppearance.Light,
            TestContext.Current.CancellationToken);

        Assert.True(result.SessionApplied);
        Assert.False(result.Persisted);
        Assert.Equal("ui_preferences.overwrite_refused", result.ErrorCode);
        Assert.Equal(UiPreferencesAppearance.Light, runtime.Current.Appearance);
        Assert.Equal(0, store.SaveCount);
    }

    private sealed class RecordingStore : IUiPreferencesStore
    {
        public string FilePath => "ui-preferences.json";

        public UiPreferencesSaveResult SaveResult { get; init; } =
            new(true, null);

        public TaskCompletionSource? SaveRelease { get; init; }

        public TaskCompletionSource SaveStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public UiPreferencesLoadState LoadState { get; init; } =
            UiPreferencesLoadState.Missing;

        public string LoadLanguage { get; set; } = UiPreferencesLanguage.System;

        public string LoadAppearance { get; set; } =
            UiPreferencesAppearance.System;

        public UiPreferencesDocument? Saved { get; private set; }

        public int SaveCount { get; private set; }

        public Task<UiPreferencesLoadResult> LoadAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult(new UiPreferencesLoadResult(
                new UiPreferencesDocument(
                    UiPreferencesSchema.Version,
                    LoadLanguage,
                    LoadAppearance,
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

        public async Task<UiPreferencesSaveResult> SaveAsync(
            UiPreferencesDocument document,
            CancellationToken cancellationToken)
        {
            Saved = document;
            SaveCount++;
            SaveStarted.TrySetResult();
            if (SaveRelease is not null)
            {
                await SaveRelease.Task.WaitAsync(cancellationToken);
            }

            return SaveResult;
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset value) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => value;
    }
}
