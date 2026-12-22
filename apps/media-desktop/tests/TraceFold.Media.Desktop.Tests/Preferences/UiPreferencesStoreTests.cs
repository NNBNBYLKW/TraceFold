using System.Text;
using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Preferences;
using TraceFold.Media.Desktop.Preferences;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Preferences;

public sealed class UiPreferencesStoreTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 10, 25, 20, 15, 0, TimeSpan.Zero);

    [Fact]
    public async Task Missing_file_returns_system_defaults_without_writing()
    {
        string root = NewRoot();
        try
        {
            var store = new FileUiPreferencesStore(
                Paths(root),
                new FixedTimeProvider(Now));

            UiPreferencesLoadResult result =
                await store.LoadAsync(TestContext.Current.CancellationToken);

            Assert.Equal(UiPreferencesLoadState.Missing, result.State);
            Assert.Equal("ui_preferences.missing", result.ErrorCode);
            Assert.Equal(UiPreferencesLanguage.System, result.Preferences.Language);
            Assert.Equal(
                UiPreferencesAppearance.System,
                result.Preferences.Appearance);
            Assert.Null(result.Preferences.ReadingSettings);
            Assert.Equal(
                Path.Combine(root, UiPreferencesContract.RelativeFileName),
                store.FilePath);
            Assert.False(File.Exists(store.FilePath));
        }
        finally
        {
            DeleteOwnedRoot(root);
        }
    }

    [Fact]
    public async Task Invalid_file_is_preserved_and_returns_defaults()
    {
        string root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var store = new FileUiPreferencesStore(
                Paths(root),
                new FixedTimeProvider(Now));
            byte[] original = Encoding.UTF8.GetBytes(
                "{\"schemaVersion\":1,\"language\":\"zh-CN\"}");
            await File.WriteAllBytesAsync(
                store.FilePath,
                original,
                TestContext.Current.CancellationToken);

            UiPreferencesLoadResult result =
                await store.LoadAsync(TestContext.Current.CancellationToken);

            Assert.Equal(UiPreferencesLoadState.Invalid, result.State);
            Assert.Equal(original, result.OriginalBytes);
            Assert.Equal(UiPreferencesLanguage.System, result.Preferences.Language);
            Assert.Equal(
                original,
                await File.ReadAllBytesAsync(
                    store.FilePath,
                    TestContext.Current.CancellationToken));
        }
        finally
        {
            DeleteOwnedRoot(root);
        }
    }

    [Fact]
    public async Task Invalid_file_is_not_overwritten_by_a_later_save()
    {
        string root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var store = new FileUiPreferencesStore(
                Paths(root),
                new FixedTimeProvider(Now));
            byte[] original = Encoding.UTF8.GetBytes("{not-json");
            await File.WriteAllBytesAsync(
                store.FilePath,
                original,
                TestContext.Current.CancellationToken);
            await store.LoadAsync(TestContext.Current.CancellationToken);

            UiPreferencesSaveResult saved = await store.SaveAsync(
                new UiPreferencesDocument(
                    UiPreferencesSchema.Version,
                    UiPreferencesLanguage.English,
                    UiPreferencesAppearance.Dark,
                    Now),
                TestContext.Current.CancellationToken);

            Assert.False(saved.Persisted);
            Assert.Equal("ui_preferences.overwrite_refused", saved.ErrorCode);
            Assert.Equal(
                original,
                await File.ReadAllBytesAsync(
                    store.FilePath,
                    TestContext.Current.CancellationToken));
        }
        finally
        {
            DeleteOwnedRoot(root);
        }
    }

    [Fact]
    public async Task Oversized_file_is_reported_invalid_and_not_overwritten()
    {
        string root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var store = new FileUiPreferencesStore(
                Paths(root),
                new FixedTimeProvider(Now));
            byte[] original = new byte[64 * 1024 + 1];
            await File.WriteAllBytesAsync(
                store.FilePath,
                original,
                TestContext.Current.CancellationToken);

            UiPreferencesLoadResult loaded =
                await store.LoadAsync(TestContext.Current.CancellationToken);

            Assert.Equal(UiPreferencesLoadState.Invalid, loaded.State);
            Assert.Equal("ui_preferences.too_large", loaded.ErrorCode);
            Assert.Null(loaded.OriginalBytes);
            Assert.Equal(
                original,
                await File.ReadAllBytesAsync(
                    store.FilePath,
                    TestContext.Current.CancellationToken));

            UiPreferencesSaveResult saved = await store.SaveAsync(
                new UiPreferencesDocument(
                    UiPreferencesSchema.Version,
                    UiPreferencesLanguage.English,
                    UiPreferencesAppearance.Dark,
                    Now),
                TestContext.Current.CancellationToken);

            Assert.False(saved.Persisted);
            Assert.Equal("ui_preferences.overwrite_refused", saved.ErrorCode);
            Assert.Equal(
                original,
                await File.ReadAllBytesAsync(
                    store.FilePath,
                    TestContext.Current.CancellationToken));
        }
        finally
        {
            DeleteOwnedRoot(root);
        }
    }

    [Fact]
    public async Task Save_writes_canonical_bytes_atomically_and_round_trips()
    {
        string root = NewRoot();
        try
        {
            var store = new FileUiPreferencesStore(
                Paths(root),
                new FixedTimeProvider(Now));
            var document = new UiPreferencesDocument(
                UiPreferencesSchema.Version,
                UiPreferencesLanguage.SimplifiedChinese,
                UiPreferencesAppearance.Dark,
                Now);

            UiPreferencesSaveResult saved =
                await store.SaveAsync(
                    document,
                    TestContext.Current.CancellationToken);
            UiPreferencesLoadResult loaded =
                await store.LoadAsync(TestContext.Current.CancellationToken);

            Assert.True(saved.Persisted);
            Assert.Equal(UiPreferencesLoadState.Loaded, loaded.State);
            Assert.Equal(document, loaded.Preferences);
            Assert.Equal(
                UiPreferencesDocumentCodec.Serialize(document),
                await File.ReadAllBytesAsync(
                    store.FilePath,
                    TestContext.Current.CancellationToken));
            Assert.Empty(Directory.GetFiles(
                root,
                $".{UiPreferencesContract.RelativeFileName}.*.tmp"));
        }
        finally
        {
            DeleteOwnedRoot(root);
        }
    }

    [Fact]
    public async Task Schema_two_reading_settings_round_trip_with_raw_bytes()
    {
        string root = NewRoot();
        try
        {
            var store = new FileUiPreferencesStore(
                Paths(root),
                new FixedTimeProvider(Now));
            var document = new UiPreferencesDocument(
                UiPreferencesSchema.ReadingSettingsVersion,
                UiPreferencesLanguage.English,
                UiPreferencesAppearance.System,
                Now,
                new UiPreferencesReadingSettings(
                    22,
                    UiPreferencesReadingColorScheme.Paper));
            byte[] expected = UiPreferencesDocumentCodec.Serialize(document);

            UiPreferencesSaveResult saved = await store.SaveAsync(
                document,
                TestContext.Current.CancellationToken);
            UiPreferencesLoadResult loaded = await store.LoadAsync(
                TestContext.Current.CancellationToken);

            Assert.True(saved.Persisted);
            Assert.Equal(UiPreferencesLoadState.Loaded, loaded.State);
            Assert.Equal(document, loaded.Preferences);
            Assert.Equal(expected, loaded.OriginalBytes);
            Assert.Equal(
                expected,
                await File.ReadAllBytesAsync(
                    store.FilePath,
                    TestContext.Current.CancellationToken));
        }
        finally
        {
            DeleteOwnedRoot(root);
        }
    }

    [Fact]
    public async Task Two_isolated_roots_do_not_share_reading_settings()
    {
        string firstRoot = NewRoot();
        string secondRoot = NewRoot();
        try
        {
            var first = new FileUiPreferencesStore(
                Paths(firstRoot),
                new FixedTimeProvider(Now));
            var second = new FileUiPreferencesStore(
                Paths(secondRoot),
                new FixedTimeProvider(Now));

            await first.SaveAsync(
                new UiPreferencesDocument(
                    UiPreferencesSchema.ReadingSettingsVersion,
                    UiPreferencesLanguage.English,
                    UiPreferencesAppearance.Light,
                    Now,
                    new UiPreferencesReadingSettings(
                        20,
                        UiPreferencesReadingColorScheme.White)),
                TestContext.Current.CancellationToken);
            await second.SaveAsync(
                new UiPreferencesDocument(
                    UiPreferencesSchema.ReadingSettingsVersion,
                    UiPreferencesLanguage.SimplifiedChinese,
                    UiPreferencesAppearance.Dark,
                    Now,
                    new UiPreferencesReadingSettings(
                        26,
                        UiPreferencesReadingColorScheme.Dark)),
                TestContext.Current.CancellationToken);

            UiPreferencesLoadResult firstLoaded = await first.LoadAsync(
                TestContext.Current.CancellationToken);
            UiPreferencesLoadResult secondLoaded = await second.LoadAsync(
                TestContext.Current.CancellationToken);

            Assert.Equal(
                new UiPreferencesReadingSettings(
                    20,
                    UiPreferencesReadingColorScheme.White),
                firstLoaded.Preferences.ReadingSettings);
            Assert.Equal(
                new UiPreferencesReadingSettings(
                    26,
                    UiPreferencesReadingColorScheme.Dark),
                secondLoaded.Preferences.ReadingSettings);
            Assert.NotEqual(
                firstLoaded.Preferences,
                secondLoaded.Preferences);
        }
        finally
        {
            DeleteOwnedRoot(firstRoot);
            DeleteOwnedRoot(secondRoot);
        }
    }

    private static AppDataPaths Paths(string root) =>
        new(
            root,
            Path.Combine(root, "media-desktop.db"),
            Path.Combine(root, "logs"),
            Path.Combine(root, "work"));

    private static string NewRoot() =>
        Path.Combine(
            Path.GetTempPath(),
            $"tracefold-ui-preferences-{Guid.NewGuid():N}");

    private static void DeleteOwnedRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset value) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => value;
    }
}
