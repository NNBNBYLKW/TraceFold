using System.Text;
using TraceFold.Media.Application.Preferences;
using Xunit;

namespace TraceFold.Media.Application.Tests.Preferences;

public sealed class UiPreferencesDocumentCodecTests
{
    private static readonly DateTimeOffset UpdatedAt =
        new(2026, 10, 25, 18, 30, 45, TimeSpan.Zero);

    [Fact]
    public void Serializes_the_canonical_strict_contract()
    {
        UiPreferencesDocument document = CreateDocument();

        string json = Encoding.UTF8.GetString(
            UiPreferencesDocumentCodec.Serialize(document))
            .ReplaceLineEndings("\n");

        Assert.Equal(
            string.Join(
                "\n",
                new[]
                {
                    "{",
                    "  \"schemaVersion\": 1,",
                    "  \"language\": \"system\",",
                    "  \"appearance\": \"system\",",
                    "  \"updatedAt\": \"2026-10-25T18:30:45.0000000Z\"",
                    "}",
                    ""
                }),
            json);
        Assert.Equal(
            "ui-preferences.json",
            UiPreferencesContract.RelativeFileName);
    }

    [Fact]
    public void Round_trips_the_typed_document()
    {
        UiPreferencesDocument original = CreateDocument();

        UiPreferencesDocument restored =
            UiPreferencesDocumentCodec.Deserialize(
                UiPreferencesDocumentCodec.Serialize(original));

        Assert.Equal(original, restored);
    }

    [Fact]
    public void Round_trips_reading_settings_in_schema_two()
    {
        UiPreferencesDocument original = CreateDocument() with
        {
            SchemaVersion = UiPreferencesSchema.ReadingSettingsVersion,
            ReadingSettings = new UiPreferencesReadingSettings(
                22,
                UiPreferencesReadingColorScheme.Paper)
        };

        string json = Encoding.UTF8.GetString(
            UiPreferencesDocumentCodec.Serialize(original))
            .ReplaceLineEndings("\n");
        UiPreferencesDocument restored =
            UiPreferencesDocumentCodec.Deserialize(
                UiPreferencesDocumentCodec.Serialize(original));

        Assert.Contains("\"schemaVersion\": 2,", json);
        Assert.Contains(
            "\"readingSettings\": {\n    \"fontSize\": 22,\n    \"colorScheme\": \"paper\"\n  }",
            json);
        Assert.Equal(original, restored);
    }

    [Theory]
    [InlineData("system", "system")]
    [InlineData("zh-Hans", "light")]
    [InlineData("en-US", "dark")]
    public void Accepts_supported_language_and_appearance_values(
        string language,
        string appearance)
    {
        UiPreferencesDocument document = CreateDocument() with
        {
            Language = language,
            Appearance = appearance
        };

        UiPreferencesDocument restored =
            UiPreferencesDocumentCodec.Deserialize(
                UiPreferencesDocumentCodec.Serialize(document));

        Assert.Equal(language, restored.Language);
        Assert.Equal(appearance, restored.Appearance);
    }

    [Theory]
    [InlineData("zh-CN", "system")]
    [InlineData("en", "system")]
    [InlineData("system", "System")]
    [InlineData("system", "high-contrast")]
    public void Rejects_unsupported_preference_values(
        string language,
        string appearance)
    {
        UiPreferencesDocument document = CreateDocument() with
        {
            Language = language,
            Appearance = appearance
        };

        Assert.Throws<InvalidDataException>(() =>
            UiPreferencesDocumentCodec.Serialize(document));
    }

    [Fact]
    public void Rejects_an_unsupported_third_schema_version()
    {
        UiPreferencesDocument document = CreateDocument() with
        {
            SchemaVersion = 3
        };

        Assert.Throws<InvalidDataException>(() =>
            UiPreferencesDocumentCodec.Serialize(document));
    }

    [Theory]
    [InlineData(13)]
    [InlineData(15)]
    [InlineData(30)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Rejects_invalid_reading_font_sizes(double fontSize)
    {
        UiPreferencesDocument document = CreateDocument() with
        {
            SchemaVersion = UiPreferencesSchema.ReadingSettingsVersion,
            ReadingSettings = new UiPreferencesReadingSettings(
                fontSize,
                UiPreferencesReadingColorScheme.Paper)
        };

        Assert.Throws<InvalidDataException>(() =>
            UiPreferencesDocumentCodec.Serialize(document));
    }

    [Theory]
    [InlineData("sepia")]
    [InlineData("Dark")]
    [InlineData("")]
    public void Rejects_invalid_reading_color_schemes(string colorScheme)
    {
        UiPreferencesDocument document = CreateDocument() with
        {
            SchemaVersion = UiPreferencesSchema.ReadingSettingsVersion,
            ReadingSettings = new UiPreferencesReadingSettings(
                18,
                colorScheme)
        };

        Assert.Throws<InvalidDataException>(() =>
            UiPreferencesDocumentCodec.Serialize(document));
    }

    [Fact]
    public void Rejects_reading_settings_without_schema_two()
    {
        UiPreferencesDocument document = CreateDocument() with
        {
            ReadingSettings = new UiPreferencesReadingSettings(
                18,
                UiPreferencesReadingColorScheme.ApplicationDefault)
        };

        Assert.Throws<InvalidDataException>(() =>
            UiPreferencesDocumentCodec.Serialize(document));
    }

    [Fact]
    public void Rejects_schema_two_without_reading_settings()
    {
        string json = Json(
            "\"schemaVersion\": 2",
            Field("language", "system"),
            Field("appearance", "system"),
            Field("updatedAt", "2026-10-25T18:30:45Z"));

        Assert.Throws<InvalidDataException>(() =>
            UiPreferencesDocumentCodec.Deserialize(
                Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void Rejects_invalid_reading_settings_wire_shapes()
    {
        UiPreferencesDocument document = CreateDocument() with
        {
            SchemaVersion = UiPreferencesSchema.ReadingSettingsVersion,
            ReadingSettings = new UiPreferencesReadingSettings(
                22,
                UiPreferencesReadingColorScheme.Paper)
        };
        string valid = Encoding.UTF8.GetString(
            UiPreferencesDocumentCodec.Serialize(document));
        string[] invalid =
        [
            valid.Replace(
                "\"colorScheme\": \"paper\"",
                "\"colorScheme\": \"paper\",\n    \"future\": true",
                StringComparison.Ordinal),
            valid.Replace(
                ",\n    \"colorScheme\": \"paper\"",
                string.Empty,
                StringComparison.Ordinal),
            valid.Replace(
                "\"fontSize\": 22,",
                "\"fontSize\": 22,\n    \"fontSize\": 24,",
                StringComparison.Ordinal)
        ];

        foreach (string json in invalid)
        {
            Assert.NotEqual(valid, json);
            Assert.Throws<InvalidDataException>(() =>
                UiPreferencesDocumentCodec.Deserialize(
                    Encoding.UTF8.GetBytes(json)));
        }
    }

    [Fact]
    public void Classifies_future_numeric_schema_as_unsupported()
    {
        string json = ValidJson().Replace(
            "\"schemaVersion\": 1",
            "\"schemaVersion\": 3",
            StringComparison.Ordinal);

        Assert.Equal(
            UiPreferencesDocumentClassification.UnsupportedSchema,
            UiPreferencesDocumentCodec.Classify(
                Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void Rejects_non_utc_updated_at_values()
    {
        UiPreferencesDocument document = CreateDocument() with
        {
            UpdatedAt = UpdatedAt.ToOffset(TimeSpan.FromHours(1))
        };

        Assert.Throws<InvalidDataException>(() =>
            UiPreferencesDocumentCodec.Serialize(document));
    }

    [Fact]
    public void Rejects_unknown_missing_duplicate_and_wrong_case_fields()
    {
        string valid = ValidJson();
        string[] invalid =
        [
            Json(
                $"\"schemaVersion\": {UiPreferencesSchema.Version}",
                Field("language", "system"),
                Field("appearance", "system"),
                Field("updatedAt", "2026-10-25T18:30:45Z"),
                Field("future", "true")),
            Json(
                $"\"schemaVersion\": {UiPreferencesSchema.Version}",
                Field("appearance", "system"),
                Field("updatedAt", "2026-10-25T18:30:45Z")),
            valid.Replace(
                "\"appearance\": \"system\",",
                "\"appearance\": \"system\",\n  \"appearance\": \"dark\",",
                StringComparison.Ordinal),
            valid.Replace(
                "\"language\"",
                "\"Language\"",
                StringComparison.Ordinal)
        ];

        foreach (string json in invalid)
        {
            Assert.Throws<InvalidDataException>(() =>
                UiPreferencesDocumentCodec.Deserialize(
                    Encoding.UTF8.GetBytes(json)));
        }
    }

    [Theory]
    [InlineData(
        "\"updatedAt\": \"2026-10-25T18:30:45Z\"",
        "\"updatedAt\": \"2026-10-25T19:30:45+01:00\"")]
    [InlineData(
        "\"updatedAt\": \"2026-10-25T18:30:45Z\"",
        "\"updatedAt\": \"2026-10-25T18:30:45z\"")]
    [InlineData(
        "\"schemaVersion\": 1",
        "\"schemaVersion\": \"1\"")]
    public void Rejects_noncanonical_json_scalars(
        string oldValue,
        string newValue)
    {
        string validJson = ValidJson();
        string json = validJson.Replace(
            oldValue,
            newValue,
            StringComparison.Ordinal);
        Assert.NotEqual(validJson, json);

        Assert.Throws<InvalidDataException>(() =>
            UiPreferencesDocumentCodec.Deserialize(
                Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void Rejects_a_null_document()
    {
        Assert.Throws<ArgumentNullException>(() =>
            UiPreferencesDocumentCodec.Serialize(null!));
    }

    private static UiPreferencesDocument CreateDocument() =>
        new(
            UiPreferencesSchema.Version,
            UiPreferencesLanguage.System,
            UiPreferencesAppearance.System,
            UpdatedAt);

    private static string ValidJson() =>
        Json(
            $"\"schemaVersion\": {UiPreferencesSchema.Version}",
            Field("language", "system"),
            Field("appearance", "system"),
            Field("updatedAt", "2026-10-25T18:30:45Z"));

    private static string Field(string name, string value) =>
        $"\"{name}\": \"{value}\"";

    private static string Json(params string[] fields) =>
        $"{{\n  {string.Join(",\n  ", fields)}\n}}";
}
