using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TraceFold.Media.Application.Analysis;

public enum AnalysisCanonicalValueKind
{
    Null,
    Boolean,
    Integer,
    String,
    Array,
    Object
}

/// <summary>
/// A deliberately small JSON value model. It avoids dictionary iteration order
/// and floating-point/date/type coercion when computing stable identities.
/// Object properties are sorted by ordinal name.
/// </summary>
public sealed class AnalysisCanonicalValue
{
    private AnalysisCanonicalValue(
        AnalysisCanonicalValueKind kind,
        bool booleanValue = false,
        long integerValue = 0,
        string? stringValue = null,
        IReadOnlyList<AnalysisCanonicalValue>? items = null,
        IReadOnlyList<KeyValuePair<string, AnalysisCanonicalValue>>?
            properties = null)
    {
        Kind = kind;
        BooleanValue = booleanValue;
        IntegerValue = integerValue;
        StringValue = stringValue;
        Items = items ?? Array.Empty<AnalysisCanonicalValue>();
        Properties = properties
            ?? Array.Empty<KeyValuePair<string, AnalysisCanonicalValue>>();
    }

    public AnalysisCanonicalValueKind Kind { get; }

    public bool BooleanValue { get; }

    public long IntegerValue { get; }

    public string? StringValue { get; }

    public IReadOnlyList<AnalysisCanonicalValue> Items { get; }

    public IReadOnlyList<KeyValuePair<string, AnalysisCanonicalValue>>
        Properties { get; }

    public static AnalysisCanonicalValue Null { get; } =
        new(AnalysisCanonicalValueKind.Null);

    public static AnalysisCanonicalValue FromBoolean(bool value) =>
        new(AnalysisCanonicalValueKind.Boolean, booleanValue: value);

    public static AnalysisCanonicalValue FromInteger(long value) =>
        new(AnalysisCanonicalValueKind.Integer, integerValue: value);

    public static AnalysisCanonicalValue FromString(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!AnalysisCanonicalJson.IsWellFormedUnicode(value))
        {
            throw new ArgumentException(
                "Canonical strings must contain well-formed Unicode.",
                nameof(value));
        }
        return new(
            AnalysisCanonicalValueKind.String,
            stringValue: value);
    }

    public static AnalysisCanonicalValue FromArray(
        IEnumerable<AnalysisCanonicalValue> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        AnalysisCanonicalValue[] items = values.ToArray();
        if (items.Any(value => value is null))
        {
            throw new ArgumentException(
                "Canonical arrays cannot contain null entries.",
                nameof(values));
        }
        return new(
            AnalysisCanonicalValueKind.Array,
            items: Array.AsReadOnly(items));
    }

    public static AnalysisCanonicalValue FromObject(
        IEnumerable<KeyValuePair<string, AnalysisCanonicalValue>> properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        KeyValuePair<string, AnalysisCanonicalValue>[] ordered = properties
            .OrderBy(property => property.Key, StringComparer.Ordinal)
            .ToArray();
        string? previous = null;
        foreach (KeyValuePair<string, AnalysisCanonicalValue> property in ordered)
        {
            if (string.IsNullOrWhiteSpace(property.Key)
                || property.Key.Any(char.IsControl)
                || !AnalysisCanonicalJson.IsWellFormedUnicode(property.Key))
            {
                throw new ArgumentException(
                    "Canonical object property names must be non-empty text.",
                    nameof(properties));
            }
            if (property.Value is null)
            {
                throw new ArgumentException(
                    "Canonical objects cannot contain null values.",
                    nameof(properties));
            }
            if (previous is not null
                && string.Equals(
                    previous,
                    property.Key,
                    StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"Duplicate canonical property '{property.Key}'.",
                    nameof(properties));
            }
            previous = property.Key;
        }
        return new(
            AnalysisCanonicalValueKind.Object,
            properties: Array.AsReadOnly(ordered));
    }
}

public static class AnalysisCanonicalJson
{
    public const string ParameterSchemaIdentity =
        "tracefold.analysis.parameters.v1";

    public const string ValueSchemaIdentity =
        "tracefold.analysis.canonical-json.v1";

    public static string Serialize(AnalysisCanonicalValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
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

    /// <summary>
    /// Hashes a versioned parameter schema plus sorted canonical JSON. Callers
    /// pass semantic parameters, not paths, historical grants or capabilities.
    /// </summary>
    public static string ComputeParameterFingerprint(
        IEnumerable<KeyValuePair<string, AnalysisCanonicalValue>> parameters)
    {
        string canonical = Serialize(
            AnalysisCanonicalValue.FromObject(parameters));
        return ComputeSha256($"{ParameterSchemaIdentity}\n{canonical}");
    }

    public static string ComputeSha256(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!IsWellFormedUnicode(value))
        {
            throw new ArgumentException(
                "Hashed text must contain well-formed Unicode.",
                nameof(value));
        }
        return Convert.ToHexString(
            SHA256.HashData(new UTF8Encoding(false, true).GetBytes(value)));
    }

    internal static bool IsWellFormedUnicode(string value)
    {
        for (int index = 0; index < value.Length; index++)
        {
            char current = value[index];
            if (char.IsHighSurrogate(current))
            {
                if (index + 1 >= value.Length
                    || !char.IsLowSurrogate(value[index + 1]))
                {
                    return false;
                }
                index++;
            }
            else if (char.IsLowSurrogate(current))
            {
                return false;
            }
        }
        return true;
    }

    private static void Write(
        Utf8JsonWriter writer,
        AnalysisCanonicalValue value)
    {
        switch (value.Kind)
        {
            case AnalysisCanonicalValueKind.Null:
                writer.WriteNullValue();
                break;
            case AnalysisCanonicalValueKind.Boolean:
                writer.WriteBooleanValue(value.BooleanValue);
                break;
            case AnalysisCanonicalValueKind.Integer:
                writer.WriteNumberValue(value.IntegerValue);
                break;
            case AnalysisCanonicalValueKind.String:
                writer.WriteStringValue(value.StringValue ?? string.Empty);
                break;
            case AnalysisCanonicalValueKind.Array:
                writer.WriteStartArray();
                foreach (AnalysisCanonicalValue item in value.Items)
                {
                    Write(writer, item);
                }
                writer.WriteEndArray();
                break;
            case AnalysisCanonicalValueKind.Object:
                writer.WriteStartObject();
                foreach (KeyValuePair<string, AnalysisCanonicalValue> property
                         in value.Properties)
                {
                    writer.WritePropertyName(property.Key);
                    Write(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(value));
        }
    }
}
