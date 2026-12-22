using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TraceFold.Media.Application.Preferences;

public enum UiPreferencesDocumentClassification
{
    Valid,
    Invalid,
    UnsupportedSchema
}

public static class UiPreferencesDocumentCodec
{
    private static readonly string[] Version1PropertyNames =
        ["schemaVersion", "language", "appearance", "updatedAt"];

    private static readonly string[] Version2PropertyNames =
    [
        "schemaVersion",
        "language",
        "appearance",
        "updatedAt",
        "readingSettings"
    ];

    private static readonly string[] ReadingSettingsPropertyNames =
        ["fontSize", "colorScheme"];

    private static readonly JsonSerializerOptions SerializerOptions =
        CreateSerializerOptions();

    public static byte[] Serialize(UiPreferencesDocument document)
    {
        ThrowIfInvalid(document);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(
            document,
            SerializerOptions);
        byte[] terminated = new byte[json.Length + 1];
        json.CopyTo(terminated, 0);
        terminated[^1] = (byte)'\n';
        return terminated;
    }

    public static UiPreferencesDocument Deserialize(ReadOnlyMemory<byte> json)
    {
        try
        {
            ValidateWireShape(json);
            UiPreferencesDocument document =
                JsonSerializer.Deserialize<UiPreferencesDocument>(
                    json.Span,
                    SerializerOptions)
                ?? throw new InvalidDataException(
                    "ui_preferences.document");
            ThrowIfInvalid(document);
            return document;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "ui_preferences.invalid_json",
                exception);
        }
    }

    public static UiPreferencesDocumentClassification Classify(
        ReadOnlyMemory<byte> json)
    {
        try
        {
            _ = Deserialize(json);
            return UiPreferencesDocumentClassification.Valid;
        }
        catch (InvalidDataException)
        {
            return HasUnsupportedNumericSchemaVersion(json)
                ? UiPreferencesDocumentClassification.UnsupportedSchema
                : UiPreferencesDocumentClassification.Invalid;
        }
    }

    private static void ValidateWireShape(ReadOnlyMemory<byte> json)
    {
        using JsonDocument document = JsonDocument.Parse(
            json,
            new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 5
            });
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("ui_preferences.root");
        }

        int schemaVersion = RequireSchemaVersion(root);
        string[] expectedProperties = schemaVersion
            == UiPreferencesSchema.ReadingSettingsVersion
                ? Version2PropertyNames
                : Version1PropertyNames;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in root.EnumerateObject())
        {
            bool known = Array.Exists(
                expectedProperties,
                name => StringComparer.Ordinal.Equals(
                    name,
                    property.Name));
            if (!known || !seen.Add(property.Name))
            {
                throw new InvalidDataException(
                    "ui_preferences.properties");
            }
        }

        if (seen.Count != expectedProperties.Length)
        {
            throw new InvalidDataException("ui_preferences.missing");
        }

        if (schemaVersion == UiPreferencesSchema.ReadingSettingsVersion)
        {
            JsonElement readingSettings =
                root.GetProperty("readingSettings");
            if (readingSettings.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(
                    "ui_preferences.reading_settings");
            }

            var readingSeen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in readingSettings.EnumerateObject())
            {
                bool known = Array.Exists(
                    ReadingSettingsPropertyNames,
                    name => StringComparer.Ordinal.Equals(
                        name,
                        property.Name));
                if (!known || !readingSeen.Add(property.Name))
                {
                    throw new InvalidDataException(
                        "ui_preferences.reading_properties");
                }
            }

            if (readingSeen.Count != ReadingSettingsPropertyNames.Length)
            {
                throw new InvalidDataException(
                    "ui_preferences.reading_missing");
            }
        }
    }

    private static void ThrowIfInvalid(UiPreferencesDocument document)
    {
        IReadOnlyList<string> errors =
            UiPreferencesDocumentValidator.Validate(document);
        if (errors.Count != 0)
        {
            throw new InvalidDataException(
                $"ui_preferences.invalid:{string.Join(',', errors)}");
        }
    }

    private static bool HasUnsupportedNumericSchemaVersion(
        ReadOnlyMemory<byte> json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 5
                });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            JsonElement[] versions = document.RootElement
                .EnumerateObject()
                .Where(property => StringComparer.Ordinal.Equals(
                    property.Name,
                    "schemaVersion"))
                .Select(property => property.Value)
                .ToArray();
            return versions.Length == 1
                && versions[0].ValueKind == JsonValueKind.Number
                && (!versions[0].TryGetInt32(out int version)
                    || version < UiPreferencesSchema.Version
                    || version > UiPreferencesSchema.MaximumSupportedVersion);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            WriteIndented = true,
            IndentCharacter = ' ',
            IndentSize = 2,
            NewLine = "\n",
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
            MaxDepth = 5
        };
        options.Converters.Add(new UtcDateTimeOffsetJsonConverter());
        return options;
    }

    private static int RequireSchemaVersion(JsonElement root)
    {
        JsonElement[] values = root.EnumerateObject()
            .Where(property => StringComparer.Ordinal.Equals(
                property.Name,
                "schemaVersion"))
            .Select(property => property.Value)
            .ToArray();
        if (values.Length != 1
            || values[0].ValueKind != JsonValueKind.Number
            || !values[0].TryGetInt32(out int version)
            || version is not
                (UiPreferencesSchema.Version
                    or UiPreferencesSchema.ReadingSettingsVersion))
        {
            throw new InvalidDataException(
                "ui_preferences.schema_version");
        }

        return version;
    }

    private sealed class UtcDateTimeOffsetJsonConverter
        : JsonConverter<DateTimeOffset>
    {
        private const string NoFractionFormat =
            "yyyy-MM-dd'T'HH:mm:ss'Z'";

        private const string FractionFormat =
            "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'";

        private const string CanonicalFormat =
            "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

        private static readonly string[] ReadFormats =
            [NoFractionFormat, FractionFormat];

        public override DateTimeOffset Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                throw new JsonException(
                    "ui_preferences.updated_at");
            }

            string? text = reader.GetString();
            if (text is null
                || !DateTimeOffset.TryParseExact(
                    text,
                    ReadFormats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal
                        | DateTimeStyles.AdjustToUniversal,
                    out DateTimeOffset value)
                || value.Offset != TimeSpan.Zero)
            {
                throw new JsonException(
                    "ui_preferences.updated_at");
            }

            return value;
        }

        public override void Write(
            Utf8JsonWriter writer,
            DateTimeOffset value,
            JsonSerializerOptions options) =>
            writer.WriteStringValue(
                value.UtcDateTime.ToString(
                    CanonicalFormat,
                    CultureInfo.InvariantCulture));
    }
}
