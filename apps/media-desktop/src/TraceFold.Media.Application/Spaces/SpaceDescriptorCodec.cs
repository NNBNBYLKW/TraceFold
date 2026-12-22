using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;

namespace TraceFold.Media.Application.Spaces;

/// <summary>Pure UTF-8 codec. Backups must capture source bytes, not reserialize.</summary>
public static class SpaceDescriptorCodec
{
    public static byte[] Serialize(SpaceDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", descriptor.SchemaVersion);
            writer.WriteNumber("writerProtocolVersion", descriptor.WriterProtocolVersion);
            writer.WriteString("spaceId", descriptor.SpaceId.ToString());
            writer.WriteString("displayName", descriptor.DisplayName);
            writer.WriteString("layoutKind", descriptor.LayoutKind);
            writer.WriteEndObject();
        }

        byte[] bytes = new byte[buffer.WrittenCount + 1];
        buffer.WrittenSpan.CopyTo(bytes);
        bytes[^1] = (byte)'\n';
        return bytes;
    }

    public static SpaceDescriptor Deserialize(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length == 0 || bytes.Length > SpaceDescriptorContract.MaximumByteLength)
        {
            throw new InvalidDataException("space.descriptor_size");
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 2
            });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("space.descriptor_root");
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (property.Name is not ("schemaVersion" or "writerProtocolVersion"
                    or "spaceId" or "displayName" or "layoutKind")
                    || !seen.Add(property.Name))
                {
                    throw new InvalidDataException("space.descriptor_properties");
                }
            }

            if (seen.Count != 5)
            {
                throw new InvalidDataException("space.descriptor_missing");
            }

            RequireVersion(root, "schemaVersion", SpaceDescriptorContract.SchemaVersion);
            RequireVersion(root, "writerProtocolVersion", SpaceDescriptorContract.WriterProtocolVersion);
            if (RequireString(root, "layoutKind") != SpaceDescriptorContract.LayoutKind)
            {
                throw new InvalidDataException("space.descriptor_layout");
            }

            if (!SpaceId.TryParse(RequireString(root, "spaceId"), out SpaceId id))
            {
                throw new InvalidDataException("space.descriptor_id");
            }

            return new SpaceDescriptor(id, RequireString(root, "displayName"));
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("space.descriptor_json", exception);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("space.descriptor_value", exception);
        }
        catch (InvalidOperationException exception)
        {
            // GetString can reject malformed Unicode even after JSON parsing.
            throw new InvalidDataException("space.descriptor_value", exception);
        }
    }

    /// <summary>Hash original bytes, including their original whitespace/newlines.</summary>
    public static string ComputeRawSha256(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes));

    private static string RequireString(JsonElement root, string name)
    {
        JsonElement value = root.GetProperty(name);
        return value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new InvalidDataException("space.descriptor_type:" + name);
    }

    private static void RequireVersion(JsonElement root, string name, int expected)
    {
        JsonElement value = root.GetProperty(name);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int version))
        {
            throw new InvalidDataException("space.descriptor_type:" + name);
        }

        if (version != expected)
        {
            throw new InvalidDataException("space.descriptor_unsupported:" + name);
        }
    }
}
