using System.Buffers;
using System.Text.Json;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

/// <summary>
/// Explicit version-3 metadata codec. Nothing routes ordinary version-2 startup through this
/// codec or upgrades a file merely by reading it. A decoded journal is never a live capability.
/// </summary>
internal static class SpaceRegistryV3Codec
{
    public const int MaximumByteLength = SpaceRegistryCodec.MaximumByteLength;
    private static readonly string[] CommonFields =
        ["userScope", "generation", "catalogState", "ownerships", "writerSessions"];

    internal static byte[] SerializeJournal(ManagedRelocationJournal journal, string userScope)
    {
        var output = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(output)) WriteJournal(writer, journal, userScope);
        return output.WrittenSpan.ToArray();
    }

    public static byte[] Serialize(SpaceRegistryV3Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var output = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(output))
        using (JsonDocument common = JsonDocument.Parse(SpaceRegistryCodec.Serialize(document.Registry)))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SpaceRegistryV3Document.SchemaVersion);
            writer.WriteNumber("writerProtocolVersion", SpaceRegistryV3Document.WriterProtocolVersion);
            foreach (string field in CommonFields)
            {
                writer.WritePropertyName(field);
                common.RootElement.GetProperty(field).WriteTo(writer);
            }
            writer.WriteStartArray("managedRelocations");
            foreach (ManagedRelocationJournal journal in document.Relocations)
                WriteJournal(writer, journal, document.Registry.UserScope);
            writer.WriteEndArray();
            writer.WriteStartArray("retiredRoots");
            foreach (SpaceRootRegistration root in document.RetiredRoots) WriteOwner(writer, root);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        if (output.WrittenCount >= MaximumByteLength) throw Invalid("size");
        byte[] result = new byte[output.WrittenCount + 1];
        output.WrittenSpan.CopyTo(result);
        result[^1] = (byte)'\n';
        return result;
    }

    public static SpaceRegistryV3Document Deserialize(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is 0 or > MaximumByteLength) throw Invalid("size");
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes.ToArray(), new JsonDocumentOptions
            { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 16 });
            JsonElement root = document.RootElement;
            Shape(root, ["schemaVersion", "writerProtocolVersion", .. CommonFields, "managedRelocations", "retiredRoots"]);
            if (Number(root, "schemaVersion") != SpaceRegistryV3Document.SchemaVersion
                || Number(root, "writerProtocolVersion") != SpaceRegistryV3Document.WriterProtocolVersion)
                throw Invalid("unsupported_protocol");

            // A pure common-field projection reuses the established strict v2 metadata validator.
            // Only the top-level v3 envelope is persisted, not this temporary parsing buffer.
            var common = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(common))
            {
                writer.WriteStartObject();
                writer.WriteNumber("schemaVersion", SpaceRegistryDocument.SchemaVersion);
                writer.WriteNumber("writerProtocolVersion", SpaceRegistryDocument.WriterProtocolVersion);
                foreach (string field in CommonFields)
                {
                    writer.WritePropertyName(field);
                    root.GetProperty(field).WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            SpaceRegistryDocument registry = SpaceRegistryCodec.Deserialize(common.WrittenMemory);
            JsonElement journals = Array(root, "managedRelocations", 128);
            JsonElement retired = Array(root, "retiredRoots", 1024);
            return new(registry, journals.EnumerateArray().Select(item => ReadJournal(item, registry.UserScope)).ToArray(),
                retired.EnumerateArray().Select(ReadOwner).ToArray());
        }
        catch (InvalidDataException) { throw; }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException
            or FormatException or OverflowException or KeyNotFoundException)
        { throw new InvalidDataException("migration.registry_v3_invalid", error); }
    }

    private static void WriteJournal(Utf8JsonWriter writer, ManagedRelocationJournal journal, string userScope)
    {
        writer.WriteStartObject();
        writer.WriteString("purpose", journal.Purpose.ToString());
        writer.WriteString("migrationId", journal.MigrationId.ToString("D"));
        writer.WriteString("maintenanceEpoch", journal.MaintenanceEpoch.ToString("D"));
        writer.WriteString("maintenanceLeaseId", journal.MaintenanceLeaseId.ToString("D"));
        writer.WriteNumber("maintenanceLeaseHeaderVersion", 3);
        writer.WritePropertyName("namespaceIdentity"); WriteIdentity(writer, journal.NamespaceIdentity);
        writer.WritePropertyName("source"); WriteOwner(writer, journal.Source);
        writer.WritePropertyName("sourceWriter");
        var sourceProjection = new SpaceRegistryDocument(userScope, journal.BaseGeneration,
            WriterCatalogState.Initialized, [journal.Source], [journal.SourceWriter]);
        using (JsonDocument source = JsonDocument.Parse(SpaceRegistryCodec.Serialize(sourceProjection)))
            source.RootElement.GetProperty("writerSessions")[0].WriteTo(writer);
        writer.WriteString("sourceLeaseSha256", journal.SourceLeaseSha256);
        writer.WriteString("maintenanceLeaseSha256", journal.MaintenanceLeaseSha256);
        writer.WriteString("targetParentPath", journal.TargetParentPath);
        writer.WritePropertyName("targetParentIdentity"); WriteIdentity(writer, journal.TargetParentIdentity);
        writer.WriteStartArray("targetSuffix");
        foreach (string component in journal.TargetSuffix) writer.WriteStringValue(component);
        writer.WriteEndArray();
        writer.WriteNumber("baseGeneration", journal.BaseGeneration);
        writer.WriteString("baseRegistrySha256", journal.BaseRegistrySha256);
        writer.WriteString("checkpoint", journal.Checkpoint.ToString());
        writer.WritePropertyName("target");
        if (journal.Target is null) writer.WriteNullValue(); else WriteOwner(writer, journal.Target);
        writer.WriteBoolean("publicationUnknown", journal.PublicationUnknown);
        writer.WriteBoolean("sourceHostClosed", journal.SourceHostClosed);
        writer.WriteBoolean("fenceReleased", journal.FenceReleased);
        writer.WritePropertyName("currentOwnerWriter");
        if (journal.CurrentOwnerWriterReference is null) writer.WriteNullValue();
        else
        {
            writer.WriteStartObject();
            writer.WriteString("spaceId", journal.CurrentOwnerWriterReference.ManagedSpaceId!.Value.ToString());
            writer.WriteString("processEpoch", journal.CurrentOwnerWriterReference.ProcessEpoch.ToString("D"));
            writer.WriteString("leaseId", journal.CurrentOwnerWriterReference.LeaseId.ToString("D"));
            writer.WriteEndObject();
        }
        writer.WriteBoolean("currentOwnerHostClosed", journal.CurrentOwnerHostClosed);
        if (journal.Recovery is not null)
        {
            ManagedRelocationRecoveryReference recovery = journal.Recovery;
            writer.WriteStartObject("recovery");
            writer.WriteString("epoch", recovery.Epoch.ToString("D"));
            writer.WriteString("leaseId", recovery.LeaseId.ToString("D"));
            writer.WriteString("selectedRegistrySha256", recovery.SelectedRegistrySha256);
            writer.WriteString("headerSha256", recovery.HeaderSha256);
            writer.WriteBoolean("ioActive", recovery.IoActive);
            writer.WriteBoolean("released", recovery.Released);
            writer.WriteString("artifactPath", recovery.ArtifactPath);
            writer.WritePropertyName("artifactIdentity");
            if (recovery.ArtifactIdentity is null) writer.WriteNullValue(); else WriteIdentity(writer, recovery.ArtifactIdentity);
            writer.WriteEndObject();
        }
        writer.WritePropertyName("evidence"); WriteEvidence(writer, journal.Evidence);
        writer.WriteEndObject();
    }

    private static ManagedRelocationJournal ReadJournal(JsonElement value, string userScope)
    {
        string[] fields = ["purpose", "migrationId", "maintenanceEpoch", "maintenanceLeaseId", "maintenanceLeaseHeaderVersion",
            "namespaceIdentity", "source", "sourceWriter", "sourceLeaseSha256", "maintenanceLeaseSha256", "targetParentPath",
            "targetParentIdentity", "targetSuffix", "baseGeneration", "baseRegistrySha256", "checkpoint", "target",
            "publicationUnknown", "sourceHostClosed", "fenceReleased", "currentOwnerWriter", "currentOwnerHostClosed", "evidence"];
        bool hasRecovery = value.TryGetProperty("recovery", out JsonElement recoveryValue);
        Shape(value, hasRecovery ? [.. fields, "recovery"] : fields);
        if (Text(value, "purpose") != nameof(ManagedSpaceMaintenancePurpose.Relocate)
            || Number(value, "maintenanceLeaseHeaderVersion") != 3)
            throw Invalid("unsupported_maintenance_protocol");
        SpaceRootRegistration source = ReadOwner(value.GetProperty("source"));
        var projection = new ArrayBufferWriter<byte>();
        using JsonDocument ownerProjection = JsonDocument.Parse(SpaceRegistryCodec.Serialize(
            new SpaceRegistryDocument(userScope, 0, WriterCatalogState.Initialized, [source], [])));
        using (var writer = new Utf8JsonWriter(projection))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SpaceRegistryDocument.SchemaVersion);
            writer.WriteNumber("writerProtocolVersion", SpaceRegistryDocument.WriterProtocolVersion);
            writer.WriteString("userScope", userScope);
            writer.WriteNumber("generation", Number(value, "baseGeneration"));
            writer.WriteString("catalogState", WriterCatalogState.Initialized.ToString());
            writer.WritePropertyName("ownerships");
            ownerProjection.RootElement.GetProperty("ownerships").WriteTo(writer);
            writer.WriteStartArray("writerSessions"); value.GetProperty("sourceWriter").WriteTo(writer); writer.WriteEndArray();
            writer.WriteEndObject();
        }
        WriterSessionRegistration sourceWriter = SpaceRegistryCodec.Deserialize(projection.WrittenMemory).WriterSessions.Single();
        string checkpoint = Text(value, "checkpoint");
        if (!Enum.TryParse(checkpoint, false, out ManagedSpaceRelocationCheckpoint phase) || !Enum.IsDefined(phase)
            || Enum.GetName(phase) != checkpoint) throw Invalid("checkpoint");
        WriterSessionReference? currentOwner = null;
        if (value.GetProperty("currentOwnerWriter").ValueKind != JsonValueKind.Null)
        {
            JsonElement owner = value.GetProperty("currentOwnerWriter");
            Shape(owner, ["spaceId", "processEpoch", "leaseId"]);
            currentOwner = WriterSessionReference.ForManaged(SpaceId.Parse(Text(owner, "spaceId")),
                GuidValue(owner, "processEpoch"), GuidValue(owner, "leaseId"));
        }
        return new(GuidValue(value, "migrationId"), GuidValue(value, "maintenanceEpoch"), GuidValue(value, "maintenanceLeaseId"),
            ReadIdentity(value.GetProperty("namespaceIdentity")), source, sourceWriter,
            Text(value, "sourceLeaseSha256"), Text(value, "maintenanceLeaseSha256"), Text(value, "targetParentPath"),
            ReadIdentity(value.GetProperty("targetParentIdentity")), Array(value, "targetSuffix", 128)
                .EnumerateArray().Select(component => component.ValueKind == JsonValueKind.String
                    ? component.GetString()! : throw Invalid("suffix")),
            Number(value, "baseGeneration"), Text(value, "baseRegistrySha256"), phase,
            value.GetProperty("target").ValueKind == JsonValueKind.Null ? null : ReadOwner(value.GetProperty("target")),
            ReadEvidence(value.GetProperty("evidence")), Boolean(value, "publicationUnknown"), Boolean(value, "sourceHostClosed"),
            Boolean(value, "fenceReleased"), currentOwner, Boolean(value, "currentOwnerHostClosed"),
            hasRecovery ? ReadRecovery(recoveryValue) : null);
    }

    private static ManagedRelocationRecoveryReference ReadRecovery(JsonElement value)
    {
        Shape(value, ["epoch", "leaseId", "selectedRegistrySha256", "headerSha256", "ioActive", "released",
            "artifactPath", "artifactIdentity"]);
        return new(GuidValue(value, "epoch"), GuidValue(value, "leaseId"), Text(value, "selectedRegistrySha256"),
            Text(value, "headerSha256"), Boolean(value, "ioActive"), Boolean(value, "released"),
            NullableText(value, "artifactPath"), value.GetProperty("artifactIdentity").ValueKind == JsonValueKind.Null
                ? null : ReadIdentity(value.GetProperty("artifactIdentity")));
    }

    private static void WriteEvidence(Utf8JsonWriter writer, ManagedRelocationEvidence value)
    {
        writer.WriteStartObject();
        writer.WriteString("inventorySha256", value.InventorySha256);
        writer.WriteString("sourceDatabaseSha256", value.SourceDatabaseSha256);
        NullableNumber(writer, "sourceDatabaseLength", value.SourceDatabaseLength);
        writer.WriteString("targetDatabaseSha256", value.TargetDatabaseSha256);
        NullableNumber(writer, "targetDatabaseLength", value.TargetDatabaseLength);
        NullableNumber(writer, "reviewInputRegistryGeneration", value.ReviewInputRegistryGeneration);
        writer.WriteString("reviewInputRegistrySha256", value.ReviewInputRegistrySha256);
        writer.WriteString("reviewSha256", value.ReviewSha256);
        writer.WriteString("sourceSnapshotRelativePath", value.SourceSnapshotRelativePath);
        writer.WriteString("sourceMainSha256", value.SourceMainSha256);
        NullableNumber(writer, "sourceMainLength", value.SourceMainLength);
        if (value.RetainedTargetArtifacts is not null)
        {
            writer.WriteStartArray("retainedTargetArtifacts");
            foreach (ManagedRelocationTargetArtifact artifact in value.RetainedTargetArtifacts)
            {
                writer.WriteStartObject();
                writer.WriteString("relativePath", artifact.RelativePath);
                writer.WriteNumber("length", artifact.Length);
                writer.WriteString("sha256", artifact.Sha256);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        writer.WritePropertyName("appliedMigrations");
        if (value.AppliedMigrations is null) writer.WriteNullValue();
        else
        {
            writer.WriteStartArray();
            foreach (string migration in value.AppliedMigrations) writer.WriteStringValue(migration);
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
    }

    private static ManagedRelocationEvidence ReadEvidence(JsonElement value)
    {
        string[] fields = ["inventorySha256", "sourceDatabaseSha256", "sourceDatabaseLength", "targetDatabaseSha256",
            "targetDatabaseLength", "reviewInputRegistryGeneration", "reviewInputRegistrySha256", "reviewSha256",
            "sourceSnapshotRelativePath", "sourceMainSha256", "sourceMainLength", "appliedMigrations"];
        bool hasArtifacts = value.TryGetProperty("retainedTargetArtifacts", out _);
        Shape(value, hasArtifacts ? [.. fields, "retainedTargetArtifacts"] : fields);
        ManagedRelocationTargetArtifact[]? artifacts = hasArtifacts ? Array(value, "retainedTargetArtifacts", 128)
            .EnumerateArray().Select(item =>
            {
                Shape(item, ["relativePath", "length", "sha256"]);
                return new ManagedRelocationTargetArtifact(Text(item, "relativePath"), Number(item, "length"), Text(item, "sha256"));
            }).ToArray() : null;
        string[]? migrations = value.GetProperty("appliedMigrations").ValueKind == JsonValueKind.Null ? null
            : Array(value, "appliedMigrations", 256).EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String
                ? item.GetString()! : throw Invalid("applied_migrations")).ToArray();
        return new(NullableText(value, "inventorySha256"), NullableText(value, "sourceDatabaseSha256"),
            NullableNumber(value, "sourceDatabaseLength"), NullableText(value, "targetDatabaseSha256"),
            NullableNumber(value, "targetDatabaseLength"), NullableNumber(value, "reviewInputRegistryGeneration"),
            NullableText(value, "reviewInputRegistrySha256"), NullableText(value, "reviewSha256"),
            NullableText(value, "sourceSnapshotRelativePath"), migrations,
            NullableText(value, "sourceMainSha256"), NullableNumber(value, "sourceMainLength"), artifacts);
    }

    private static void WriteOwner(Utf8JsonWriter writer, SpaceRootRegistration owner)
    {
        writer.WriteStartObject();
        writer.WriteString("spaceId", owner.SpaceId.ToString());
        writer.WriteString("canonicalPath", owner.CanonicalPath);
        writer.WritePropertyName("identity"); WriteIdentity(writer, owner.Identity);
        writer.WriteString("descriptorSha256", owner.DescriptorSha256);
        writer.WriteEndObject();
    }

    private static SpaceRootRegistration ReadOwner(JsonElement value)
    {
        Shape(value, ["spaceId", "canonicalPath", "identity", "descriptorSha256"]);
        return new(SpaceId.Parse(Text(value, "spaceId")), Text(value, "canonicalPath"),
            ReadIdentity(value.GetProperty("identity")), Text(value, "descriptorSha256"));
    }

    private static void WriteIdentity(Utf8JsonWriter writer, RootIdentity identity)
    {
        writer.WriteStartObject();
        writer.WriteNumber("volumeSerialNumber", identity.VolumeSerialNumber);
        writer.WriteString("fileId", identity.FileId);
        writer.WriteEndObject();
    }
    private static RootIdentity ReadIdentity(JsonElement value)
    {
        Shape(value, ["volumeSerialNumber", "fileId"]);
        if (!value.GetProperty("volumeSerialNumber").TryGetUInt64(out ulong serial)) throw Invalid("identity");
        return new(serial, Text(value, "fileId"));
    }
    private static void Shape(JsonElement value, string[] names)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid("object");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in value.EnumerateObject())
            if (!names.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name)) throw Invalid("shape");
        if (seen.Count != names.Length) throw Invalid("missing");
    }
    private static JsonElement Array(JsonElement value, string name, int maximum)
    {
        JsonElement result = value.GetProperty(name);
        if (result.ValueKind != JsonValueKind.Array || result.GetArrayLength() > maximum) throw Invalid("array");
        return result;
    }
    private static string Text(JsonElement value, string name) => value.GetProperty(name).ValueKind == JsonValueKind.String
        ? value.GetProperty(name).GetString()! : throw Invalid("text");
    private static string? NullableText(JsonElement value, string name) => value.GetProperty(name).ValueKind == JsonValueKind.Null
        ? null : Text(value, name);
    private static long Number(JsonElement value, string name) => value.GetProperty(name).TryGetInt64(out long number)
        ? number : throw Invalid("number");
    private static long? NullableNumber(JsonElement value, string name) => value.GetProperty(name).ValueKind == JsonValueKind.Null
        ? null : Number(value, name);
    private static void NullableNumber(Utf8JsonWriter writer, string name, long? value)
    { if (value is long number) writer.WriteNumber(name, number); else writer.WriteNull(name); }
    private static bool Boolean(JsonElement value, string name) => value.GetProperty(name).ValueKind switch
    { JsonValueKind.True => true, JsonValueKind.False => false, _ => throw Invalid("boolean") };
    private static Guid GuidValue(JsonElement value, string name) => Guid.TryParseExact(Text(value, name), "D", out Guid id)
        && id != Guid.Empty ? id : throw Invalid("guid");
    private static InvalidDataException Invalid(string reason) => new("migration.registry_v3_" + reason);
}
