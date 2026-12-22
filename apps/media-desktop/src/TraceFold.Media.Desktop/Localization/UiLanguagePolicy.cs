using System.Globalization;
using TraceFold.Media.Application.Preferences;
using Microsoft.Windows.Globalization;

namespace TraceFold.Media.Desktop.Localization;

public static class UiLanguagePolicy
{
    public const string SimplifiedChineseResourceLanguage = "zh-Hans";
    public const string EnglishResourceLanguage = "en-US";

    public static string ResolveResourceLanguage(
        string storedLanguage,
        CultureInfo systemCulture)
    {
        ArgumentNullException.ThrowIfNull(systemCulture);
        if (StringComparer.Ordinal.Equals(
            storedLanguage,
            UiPreferencesLanguage.SimplifiedChinese))
        {
            return SimplifiedChineseResourceLanguage;
        }

        if (StringComparer.Ordinal.Equals(
            storedLanguage,
            UiPreferencesLanguage.English))
        {
            return EnglishResourceLanguage;
        }

        if (StringComparer.Ordinal.Equals(
            storedLanguage,
            UiPreferencesLanguage.System))
        {
            return IsChinese(systemCulture)
                ? SimplifiedChineseResourceLanguage
                : EnglishResourceLanguage;
        }

        return EnglishResourceLanguage;
    }

    public static string ResolveSystemResourceLanguage(
        CultureInfo? systemCulture = null) =>
        IsChinese(systemCulture ?? CultureInfo.CurrentUICulture)
            ? SimplifiedChineseResourceLanguage
            : EnglishResourceLanguage;

    public static void ApplyToProcess(string resourceLanguage) =>
        ApplicationLanguages.PrimaryLanguageOverride = resourceLanguage;

    private static bool IsChinese(CultureInfo culture) =>
        StringComparer.OrdinalIgnoreCase.Equals(
            culture.TwoLetterISOLanguageName,
            "zh")
        || StringComparer.OrdinalIgnoreCase.Equals(
            culture.Parent.TwoLetterISOLanguageName,
            "zh");
}
