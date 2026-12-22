using System.Globalization;
using TraceFold.Media.Application.Preferences;
using TraceFold.Media.Desktop.Localization;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Localization;

public sealed class UiLanguagePolicyTests
{
    [Theory]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh-SG", "zh-Hans")]
    [InlineData("en-GB", "en-US")]
    [InlineData("fr-FR", "en-US")]
    public void System_language_maps_to_a_supported_resource_language(
        string cultureName,
        string expected)
    {
        Assert.Equal(
            expected,
            UiLanguagePolicy.ResolveResourceLanguage(
                UiPreferencesLanguage.System,
                new CultureInfo(cultureName)));
    }

    [Theory]
    [InlineData(UiPreferencesLanguage.SimplifiedChinese, "zh-Hans")]
    [InlineData(UiPreferencesLanguage.English, "en-US")]
    public void Explicit_language_remains_canonical(
        string storedLanguage,
        string expected)
    {
        Assert.Equal(
            expected,
            UiLanguagePolicy.ResolveResourceLanguage(
                storedLanguage,
                new CultureInfo("zh-CN")));
    }
}
