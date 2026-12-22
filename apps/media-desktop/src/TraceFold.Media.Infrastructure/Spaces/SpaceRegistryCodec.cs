using System.Buffers;
using System.Text.Json;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>Pure registry metadata codec, never a second space-descriptor codec.</summary>
public static class SpaceRegistryCodec
{
    public const int MaximumByteLength = 1024 * 1024;

    public static byte[] Serialize(SpaceRegistryDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        foreach (WriterSessionRegistration session in document.WriterSessions)
        {
            if (session.LeaseHeaderVersion is not (1 or 2))
                throw new InvalidDataException("space.registry_unsupported_lease_header");
            foreach (WriterRootRegistration root in session.Roots) RequireV2Purpose(root.Purpose);
        }
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SpaceRegistryDocument.SchemaVersion);
            writer.WriteNumber("writerProtocolVersion", SpaceRegistryDocument.WriterProtocolVersion);
            writer.WriteString("userScope", document.UserScope);
            writer.WriteNumber("generation", document.Generation);
            writer.WriteString("catalogState", document.CatalogState.ToString());
            writer.WriteStartArray("ownerships");
            foreach (SpaceRootRegistration owner in document.Ownerships)
            {
                writer.WriteStartObject();
                writer.WriteString("spaceId", owner.SpaceId.ToString());
                writer.WriteString("canonicalPath", owner.CanonicalPath);
                WriteIdentity(writer, owner.Identity);
                writer.WriteString("descriptorSha256", owner.DescriptorSha256);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("writerSessions");
            foreach (WriterSessionRegistration session in document.WriterSessions)
            {
                writer.WriteStartObject();
                writer.WriteString("ownerKind", session.Reference.Kind.ToString());
                writer.WriteString("ownerId", session.Reference.Kind == WriterOwnerKind.Legacy
                    ? session.Reference.LegacyOwnerInstanceId!.Value.Value.ToString("D")
                    : session.Reference.ManagedSpaceId!.Value.ToString());
                writer.WriteString("processEpoch", session.Reference.ProcessEpoch.ToString("D"));
                writer.WriteString("leaseId", session.Reference.LeaseId.ToString("D"));
                writer.WriteString("state", session.State.ToString());
                writer.WriteString("phase", session.Phase.ToString());
                writer.WriteNumber("revision", session.Revision);
                writer.WriteNumber("leaseHeaderVersion", session.LeaseHeaderVersion);
                writer.WriteStartArray("roots");
                foreach (WriterRootRegistration root in session.Roots)
                {
                    writer.WriteStartObject();
                    writer.WriteString("anchorPath", root.AnchorPath);
                    WriteIdentity(writer, root.AnchorIdentity);
                    writer.WriteString("purpose", root.Purpose.ToString());
                    if (root.OperationId == Guid.Empty) writer.WriteNull("operationId");
                    else writer.WriteString("operationId", root.OperationId.ToString("D"));
                    if (root.OriginParentPath is not null)
                    {
                        writer.WriteString("originParentPath", root.OriginParentPath);
                        writer.WriteStartObject("originParentIdentity");
                        WriteIdentity(writer, root.OriginParentIdentity!);
                        writer.WriteEndObject();
                    }
                    writer.WriteStartArray("components");
                    foreach (string component in root.UnresolvedComponents) writer.WriteStringValue(component);
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        if (buffer.WrittenCount + 1 > MaximumByteLength)
        {
            throw new InvalidDataException("space.registry_size");
        }

        byte[] result = new byte[buffer.WrittenCount + 1];
        buffer.WrittenSpan.CopyTo(result);
        result[^1] = (byte)'\n';
        return result;
    }

    public static SpaceRegistryDocument Deserialize(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length == 0 || bytes.Length > MaximumByteLength)
        {
            throw new InvalidDataException("space.registry_size");
        }

        try
        {
            using JsonDocument json = JsonDocument.Parse(bytes, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 8
            });
            JsonElement root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("space.registry_object");
            if (!root.TryGetProperty("schemaVersion", out _) || !root.TryGetProperty("writerProtocolVersion", out _))
                throw new InvalidDataException("space.registry_missing");
            if (Number(root, "schemaVersion") != SpaceRegistryDocument.SchemaVersion
                || Number(root, "writerProtocolVersion") != SpaceRegistryDocument.WriterProtocolVersion)
            {
                throw new InvalidDataException("space.registry_unsupported_protocol");
            }
            Shape(root, ["schemaVersion", "writerProtocolVersion", "userScope", "generation", "catalogState", "ownerships", "writerSessions"]);

            JsonElement ownersJson = Array(root, "ownerships");
            JsonElement claimsJson = Array(root, "writerSessions");
            if (ownersJson.GetArrayLength() > 1024 || claimsJson.GetArrayLength() > 1024)
            {
                throw new InvalidDataException("space.registry_entries");
            }

            var owners = new List<SpaceRootRegistration>();
            foreach (JsonElement owner in ownersJson.EnumerateArray())
            {
                Shape(owner, ["spaceId", "canonicalPath", "volumeSerialNumber", "fileId", "descriptorSha256"]);
                owners.Add(new SpaceRootRegistration(
                    SpaceId.Parse(Text(owner, "spaceId")), Text(owner, "canonicalPath"),
                    Identity(owner), Text(owner, "descriptorSha256")));
            }

            var sessions = new List<WriterSessionRegistration>();
            foreach (JsonElement session in claimsJson.EnumerateArray())
            {
                Shape(session, ["ownerKind", "ownerId", "processEpoch", "leaseId", "state", "phase", "revision", "leaseHeaderVersion", "roots"]);
                WriterOwnerKind kind = EnumValue<WriterOwnerKind>(session, "ownerKind");
                Guid ownerId = GuidValue(session, "ownerId");
                Guid epoch = GuidValue(session, "processEpoch");
                Guid lease = GuidValue(session, "leaseId");
                WriterSessionReference reference = kind switch
                {
                    WriterOwnerKind.Legacy => WriterSessionReference.ForLegacy(new LegacyOwnerInstanceId(ownerId), epoch, lease),
                    WriterOwnerKind.Managed => WriterSessionReference.ForManaged(new SpaceId(ownerId), epoch, lease),
                    _ => throw new InvalidDataException("space.registry_owner_kind")
                };
                JsonElement rootsJson = Array(session, "roots");
                if (rootsJson.GetArrayLength() is 0 or > WriterAdmissionProtocol.MaximumRootsPerSession)
                    throw new InvalidDataException("space.registry_root_count");
                var roots = new List<WriterRootRegistration>();
                foreach (JsonElement rootJson in rootsJson.EnumerateArray())
                {
                    bool hasPurpose = rootJson.TryGetProperty("purpose", out _) || rootJson.TryGetProperty("operationId", out _);
                    bool hasOrigin = rootJson.TryGetProperty("originParentPath", out _) || rootJson.TryGetProperty("originParentIdentity", out _);
                    Shape(rootJson, hasOrigin
                        ? ["anchorPath", "volumeSerialNumber", "fileId", "components", "purpose", "operationId", "originParentPath", "originParentIdentity"]
                        : hasPurpose
                        ? ["anchorPath", "volumeSerialNumber", "fileId", "components", "purpose", "operationId"]
                        : ["anchorPath", "volumeSerialNumber", "fileId", "components"]);
                    JsonElement componentsJson = Array(rootJson, "components");
                    if (componentsJson.GetArrayLength() > 128) throw new InvalidDataException("space.registry_components");
                    string[] components = componentsJson.EnumerateArray().Select(value => value.ValueKind == JsonValueKind.String
                        ? value.GetString()! : throw new InvalidDataException("space.registry_component_type")).ToArray();
                    WriterRootPurpose purpose = hasPurpose ? EnumValue<WriterRootPurpose>(rootJson, "purpose") : WriterRootPurpose.General;
                    RequireV2Purpose(purpose);
                    Guid operationId = !hasPurpose || rootJson.GetProperty("operationId").ValueKind == JsonValueKind.Null
                        ? Guid.Empty : GuidValue(rootJson, "operationId");
                    RootIdentity? origin = null;
                    if (hasOrigin)
                    {
                        JsonElement originJson = rootJson.GetProperty("originParentIdentity");
                        Shape(originJson, ["volumeSerialNumber", "fileId"]);
                        origin = Identity(originJson);
                    }
                    roots.Add(new WriterRootRegistration(Text(rootJson, "anchorPath"), Identity(rootJson), components, purpose, operationId,
                        hasOrigin ? Text(rootJson, "originParentPath") : null, origin));
                }
                long headerVersion = Number(session, "leaseHeaderVersion");
                if (headerVersion is not (1 or 2)) throw new InvalidDataException("space.registry_lease_protocol");
                sessions.Add(new WriterSessionRegistration(reference, EnumValue<WriterSessionState>(session, "state"),
                    EnumValue<WriterRegistrationPhase>(session, "phase"), Number(session, "revision"), (int)headerVersion, roots));
            }

            return new SpaceRegistryDocument(Text(root, "userScope"), Number(root, "generation"),
                EnumValue<WriterCatalogState>(root, "catalogState"), owners, sessions);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or FormatException or InvalidOperationException)
        {
            throw new InvalidDataException("space.registry_invalid", exception);
        }
    }

    internal static void RequireV2Purpose(WriterRootPurpose purpose)
    {
        // The shared enum may grow for a later protocol. Enum.IsDefined alone must not
        // silently teach this version-2 wire format to admit new writer purposes.
        if (purpose is not (WriterRootPurpose.General or WriterRootPurpose.ManagedRestoreStaging
            or WriterRootPurpose.ManagedTemporaryWork or WriterRootPurpose.ManagedBackupDestination
            or WriterRootPurpose.ManagedLibraryIncoming or WriterRootPurpose.LegacyRestoreStaging
            or WriterRootPurpose.LegacyTemporaryWork or WriterRootPurpose.LegacyBackupDestination
            or WriterRootPurpose.LegacyLibraryIncoming))
            throw new InvalidDataException("space.registry_unsupported_purpose");
    }

    private static T EnumValue<T>(JsonElement element, string name) where T : struct, Enum
    {
        string text = Text(element, name);
        return Enum.TryParse(text, ignoreCase: false, out T value) && Enum.IsDefined(value)
            && Enum.GetName(value) == text ? value : throw new InvalidDataException("space.registry_enum:" + name);
    }

    private static void WriteIdentity(Utf8JsonWriter writer, RootIdentity identity)
    {
        writer.WriteNumber("volumeSerialNumber", identity.VolumeSerialNumber);
        writer.WriteString("fileId", identity.FileId);
    }

    private static RootIdentity Identity(JsonElement element)
    {
        JsonElement volume = element.GetProperty("volumeSerialNumber");
        if (volume.ValueKind != JsonValueKind.Number || !volume.TryGetUInt64(out ulong serial))
        {
            throw new InvalidDataException("space.registry_identity");
        }

        return new RootIdentity(serial, Text(element, "fileId"));
    }

    private static void Shape(JsonElement element, string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("space.registry_object");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!names.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name))
            {
                throw new InvalidDataException("space.registry_properties");
            }
        }

        if (seen.Count != names.Length)
        {
            throw new InvalidDataException("space.registry_missing");
        }
    }

    private static string Text(JsonElement element, string name)
    {
        JsonElement value = element.GetProperty(name);
        return value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new InvalidDataException("space.registry_type:" + name);
    }

    private static long Number(JsonElement element, string name)
    {
        JsonElement value = element.GetProperty(name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)
            ? number
            : throw new InvalidDataException("space.registry_type:" + name);
    }

    private static JsonElement Array(JsonElement element, string name)
    {
        JsonElement value = element.GetProperty(name);
        return value.ValueKind == JsonValueKind.Array
            ? value
            : throw new InvalidDataException("space.registry_type:" + name);
    }

    private static Guid GuidValue(JsonElement element, string name)
    {
        string text = Text(element, name);
        return Guid.TryParseExact(text, "D", out Guid value) && value != Guid.Empty
            && text == value.ToString("D")
            ? value
            : throw new InvalidDataException("space.registry_guid:" + name);
    }
}
