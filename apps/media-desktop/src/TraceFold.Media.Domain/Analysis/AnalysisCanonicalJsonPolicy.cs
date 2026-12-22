using System.Buffers;
using System.Text;
using System.Text.Json;

namespace TraceFold.Media.Domain.Analysis;

/// <summary>
/// Accepts the restricted canonical JSON profile used by analysis contracts:
/// no duplicate object keys, ordinal-sorted object keys, preserved array order,
/// null/Boolean/64-bit integer/String values, and no insignificant whitespace.
/// </summary>
public static class AnalysisCanonicalJsonPolicy
{
    public const int MaximumDepth = 64;

    public static bool IsCanonical(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using JsonDocument document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = MaximumDepth
                });
            string canonical = Serialize(document.RootElement);
            return string.Equals(json, canonical, StringComparison.Ordinal);
        }
        catch (Exception error) when (
            error is JsonException
            or ArgumentException
            or InvalidOperationException)
        {
            return false;
        }
    }

    public static string RequireCanonical(string json, string contractCode)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentException.ThrowIfNullOrWhiteSpace(contractCode);
        if (!IsCanonical(json))
        {
            throw new AnalysisContractException(contractCode);
        }
        return json;
    }

    public static string Canonicalize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using JsonDocument document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = MaximumDepth
                });
            return Serialize(document.RootElement);
        }
        catch (JsonException error)
        {
            throw new ArgumentException(
                "The value is not a supported JSON document.",
                nameof(json),
                error);
        }
        catch (InvalidOperationException error)
        {
            throw new ArgumentException(
                "The value is outside the canonical JSON profile.",
                nameof(json),
                error);
        }
    }

    private static string Serialize(JsonElement value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(
                   buffer,
                   new JsonWriterOptions { Indented = false }))
        {
            Write(writer, value);
            writer.Flush();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Write(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Null:
                writer.WriteNullValue();
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            case JsonValueKind.Number:
                if (!value.TryGetInt64(out long integer))
                {
                    throw new InvalidOperationException(
                        "Only signed 64-bit integers are canonical numbers.");
                }
                writer.WriteNumberValue(integer);
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(
                    value.GetString() ?? throw new InvalidOperationException(
                        "Canonical strings cannot be null."));
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement item in value.EnumerateArray())
                {
                    Write(writer, item);
                }
                writer.WriteEndArray();
                break;
            case JsonValueKind.Object:
                JsonProperty[] properties = value
                    .EnumerateObject()
                    .OrderBy(property => property.Name, StringComparer.Ordinal)
                    .ToArray();
                if (properties
                    .Select(property => property.Name)
                    .Distinct(StringComparer.Ordinal)
                    .Count() != properties.Length)
                {
                    throw new InvalidOperationException(
                        "Canonical objects cannot contain duplicate keys.");
                }
                writer.WriteStartObject();
                foreach (JsonProperty property in properties)
                {
                    writer.WritePropertyName(property.Name);
                    Write(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            default:
                throw new InvalidOperationException(
                    "Unsupported JSON value kind.");
        }
    }
}
