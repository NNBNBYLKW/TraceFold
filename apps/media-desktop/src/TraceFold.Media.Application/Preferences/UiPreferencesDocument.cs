namespace TraceFold.Media.Application.Preferences;

public static class UiPreferencesContract
{
    public const string RelativeFileName = "ui-preferences.json";
}

public static class UiPreferencesSchema
{
    public const int Version = 1;
    public const int ReadingSettingsVersion = 2;
    public const int MaximumSupportedVersion = ReadingSettingsVersion;
}

public static class UiPreferencesLanguage
{
    public const string System = "system";
    public const string SimplifiedChinese = "zh-Hans";
    public const string English = "en-US";

    public static IReadOnlyList<string> Supported { get; } =
        [System, SimplifiedChinese, English];
}

public static class UiPreferencesAppearance
{
    public const string System = "system";
    public const string Light = "light";
    public const string Dark = "dark";

    public static IReadOnlyList<string> Supported { get; } =
        [System, Light, Dark];
}

public static class UiPreferencesReadingColorScheme
{
    public const string ApplicationDefault = "application-default";
    public const string White = "white";
    public const string Paper = "paper";
    public const string Dark = "dark";

    public static IReadOnlyList<string> Supported { get; } =
        [ApplicationDefault, White, Paper, Dark];
}

public static class UiPreferencesReadingLimits
{
    public const double DefaultFontSize = 18;
    public const double MinimumFontSize = 14;
    public const double MaximumFontSize = 28;
    public const double FontSizeStep = 2;
}

public sealed record UiPreferencesReadingSettings(
    double FontSize,
    string ColorScheme);

public sealed record UiPreferencesDocument(
    int SchemaVersion,
    string Language,
    string Appearance,
    DateTimeOffset UpdatedAt,
    UiPreferencesReadingSettings? ReadingSettings = null);

public static class UiPreferencesDocumentValidator
{
    public static IReadOnlyList<string> Validate(
        UiPreferencesDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var errors = new List<string>();

        if (document.SchemaVersion is not
            (UiPreferencesSchema.Version
                or UiPreferencesSchema.ReadingSettingsVersion))
        {
            errors.Add("ui_preferences.schema_version");
        }
        else if (document.SchemaVersion == UiPreferencesSchema.Version
                 && document.ReadingSettings is not null)
        {
            errors.Add("ui_preferences.reading_settings_unexpected");
        }
        else if (document.SchemaVersion
                 == UiPreferencesSchema.ReadingSettingsVersion
                 && document.ReadingSettings is null)
        {
            errors.Add("ui_preferences.reading_settings_missing");
        }

        if (!UiPreferencesLanguage.Supported.Contains(
                document.Language,
                StringComparer.Ordinal))
        {
            errors.Add("ui_preferences.language");
        }

        if (!UiPreferencesAppearance.Supported.Contains(
                document.Appearance,
                StringComparer.Ordinal))
        {
            errors.Add("ui_preferences.appearance");
        }

        if (document.ReadingSettings is { } reading)
        {
            bool supportedFontSize =
                double.IsFinite(reading.FontSize)
                && reading.FontSize
                    >= UiPreferencesReadingLimits.MinimumFontSize
                && reading.FontSize
                    <= UiPreferencesReadingLimits.MaximumFontSize
                && Math.Abs(
                    reading.FontSize
                    - UiPreferencesReadingLimits.MinimumFontSize) 
                    % UiPreferencesReadingLimits.FontSizeStep
                    < double.Epsilon;
            if (!supportedFontSize)
            {
                errors.Add("ui_preferences.reading_font_size");
            }

            if (!UiPreferencesReadingColorScheme.Supported.Contains(
                    reading.ColorScheme,
                    StringComparer.Ordinal))
            {
                errors.Add("ui_preferences.reading_color_scheme");
            }
        }

        if (document.UpdatedAt == default
            || document.UpdatedAt.Offset != TimeSpan.Zero)
        {
            errors.Add("ui_preferences.updated_at");
        }

        return errors;
    }
}
