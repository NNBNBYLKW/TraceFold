using TraceFold.Media.Application.Common;
using TraceFold.Media.Application.Preferences;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Preferences;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Preferences;

public sealed class UiPreferencesStartupTests
{
    [Fact]
    public async Task Session_preferences_are_not_reported_as_persisted()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-ui-session",
            Guid.NewGuid().ToString("N"));
        var paths = new AppDataPaths(
            root,
            Path.Combine(root, "media-desktop.db"),
            Path.Combine(root, "logs"),
            Path.Combine(root, "work"));
        UiPreferencesStartupState startup =
            UiPreferencesStartup.LoadInMemory(
                paths,
                _ => { });
        UiPreferencesApplyResult saved =
            await startup.Runtime.SaveAsync(
                UiPreferencesLanguage.System,
                UiPreferencesAppearance.Dark,
                TestContext.Current.CancellationToken);

        Assert.True(saved.SessionApplied);
        Assert.False(saved.Persisted);
        Assert.Equal("ui_preferences.session_only", saved.ErrorCode);
    }

    [Fact]
    public async Task Explicit_paths_load_preferences_for_the_selected_space()
    {
        string parent = Path.Combine(
            Path.GetTempPath(),
            "tracefold-ui-startup",
            Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppDataPaths(
                Path.Combine(parent, "space"),
                Path.Combine(parent, "space", "database", "space.db"),
                Path.Combine(parent, "logs"),
                Path.Combine(parent, "work"));
            var store = new FileUiPreferencesStore(paths);
            UiPreferencesSaveResult saved = await store.SaveAsync(
                new UiPreferencesDocument(
                    UiPreferencesSchema.Version,
                    UiPreferencesLanguage.English,
                    UiPreferencesAppearance.Dark,
                    DateTimeOffset.UtcNow),
                TestContext.Current.CancellationToken);
            Assert.True(saved.Persisted);
            string? appliedLanguage = null;

            UiPreferencesStartupState startup = UiPreferencesStartup.Load(
                paths,
                language => appliedLanguage = language);

            Assert.Same(paths, startup.Paths);
            Assert.Equal(
                UiPreferencesLanguage.English,
                startup.Runtime.Current.Language);
            Assert.Equal(
                UiPreferencesAppearance.Dark,
                startup.Runtime.Current.Appearance);
            Assert.Equal(
                UiLanguagePolicy.EnglishResourceLanguage,
                appliedLanguage);
        }
        finally
        {
            if (Directory.Exists(parent))
            {
                Directory.Delete(parent, recursive: true);
            }
        }
    }
}
