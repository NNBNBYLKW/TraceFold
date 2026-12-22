using System.Buffers;
using System.Text.Json;
using TraceFold.Media.Application.Spaces;

namespace TraceFold.Media.Infrastructure.Spaces;

internal enum ManagedSpaceRenameIntentState
{
    Prepared,
    Completed
}

/// <summary>
/// Namespace-local recovery intent for one exact managed-space rename.
/// It stores the bounded metadata bytes needed to resume or finish the operation;
/// it grants no writer, root, database, migration, or launch authority.
/// </summary>
internal sealed record ManagedSpaceRenameIntent(
    Guid OperationId,
    ManagedSpaceRenameIntentState State,
    SpaceId InitiatingSpaceId,
    SpaceId TargetSpaceId,
    string CanonicalRoot,
    RootIdentity RootIdentity,
    string OldDisplayName,
    string NewDisplayName,
    string OldDescriptorSha256,
    string NewDescriptorSha256,
    byte[] OldDescriptorBytes,
    byte[] NewDescriptorBytes,
    string OldJournalSha256,
    string NewJournalSha256,
    byte[] OldJournalBytes,
    byte[] NewJournalBytes,
    long BaseRegistryGeneration,
    string BaseRegistrySha256,
    DateTimeOffset CreatedAtUtc)
{
    internal const int MaximumByteLength = 64 * 1024;
    private const string Prefix = "space-rename-";
    private const string Suffix = ".json";

    public ManagedSpaceRenameIntent WithState(
        ManagedSpaceRenameIntentState state) =>
        this with { State = state };

    public PendingManagedSpaceRename ToPending() =>
        new(
            OperationId,
            InitiatingSpaceId,
            OldDisplayName,
            NewDisplayName,
            NewDescriptorSha256,
            DetailCode);

    public string DetailCode => State switch
    {
        ManagedSpaceRenameIntentState.Prepared =>
            "space.rename.intent_prepared",
        ManagedSpaceRenameIntentState.Completed =>
            "space.rename.intent_completed",
        _ => "space.rename.intent_unknown"
    };

    public static string PathFor(
        string namespaceDirectory,
        SpaceId targetSpaceId) =>
        Path.Combine(
            namespaceDirectory,
            Prefix + targetSpaceId.ToString() + Suffix);

    public static ManagedSpaceRenameIntent Create(
        Guid operationId,
        SpaceId initiatingSpaceId,
        SpaceId targetSpaceId,
        string canonicalRoot,
        RootIdentity rootIdentity,
        string oldDisplayName,
        string newDisplayName,
        byte[] oldDescriptorBytes,
        byte[] newDescriptorBytes,
        byte[] oldJournalBytes,
        byte[] newJournalBytes,
        long baseRegistryGeneration,
        string baseRegistrySha256) =>
        new(
            operationId,
            ManagedSpaceRenameIntentState.Prepared,
            initiatingSpaceId,
            targetSpaceId,
            canonicalRoot,
            rootIdentity,
            oldDisplayName,
            newDisplayName,
            SpaceDescriptorCodec.ComputeRawSha256(
                oldDescriptorBytes),
            SpaceDescriptorCodec.ComputeRawSha256(
                newDescriptorBytes),
            oldDescriptorBytes.ToArray(),
            newDescriptorBytes.ToArray(),
            SpaceDescriptorCodec.ComputeRawSha256(
                oldJournalBytes),
            SpaceDescriptorCodec.ComputeRawSha256(
                newJournalBytes),
            oldJournalBytes.ToArray(),
            newJournalBytes.ToArray(),
            baseRegistryGeneration,
            NormalizeSha256(
                baseRegistrySha256),
            DateTimeOffset.UtcNow);

    public static ManagedSpaceRenameIntent? TryRead(
        string path) =>
        TryReadSnapshot(path, out _);

    public static ManagedSpaceRenameIntent? TryReadSnapshot(
        string path,
        out string rawSha256)
    {
        rawSha256 = string.Empty;
        try
        {
            byte[] bytes = SpaceRegistryFile.ReadFile(
                path,
                MaximumByteLength);
            ManagedSpaceRenameIntent intent =
                Deserialize(bytes);
            rawSha256 =
                SpaceDescriptorCodec.ComputeRawSha256(
                    bytes);
            return intent;
        }
        catch (IOException exception)
            when ((exception.HResult & 0xffff) is 2 or 3)
        {
            return null;
        }
    }

    public void WriteCreateNew(string path)
    {
        byte[] bytes = Serialize();
        string directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException(
                "space.rename.intent_directory");
        string temporary = Path.Combine(
            directory,
            ".space-rename-intent-" +
            Guid.NewGuid().ToString("N") +
            ".pending");
        using (var stream = new FileStream(
            temporary,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
        File.Move(
            temporary,
            path,
            overwrite: false);
    }

    public void PublishCompleted(string path)
    {
        SpaceMetadataPublication.Publish(
            path,
            Serialize(),
            WithState(
                ManagedSpaceRenameIntentState.Completed)
                .Serialize());
    }

    public static void Delete(string path) =>
        File.Delete(path);

    public byte[] Serialize()
    {
        Validate();
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString(
                "schema",
                "tracefold.managed-space-rename-intent");
            writer.WriteNumber("schemaVersion", 1);
            writer.WriteString(
                "operationId",
                OperationId.ToString("D"));
            writer.WriteString(
                "state",
                State == ManagedSpaceRenameIntentState.Prepared
                    ? "prepared"
                    : "completed");
            writer.WriteString(
                "initiatingSpaceId",
                InitiatingSpaceId.ToString());
            writer.WriteString(
                "targetSpaceId",
                TargetSpaceId.ToString());
            writer.WriteString(
                "canonicalRoot",
                CanonicalRoot);
            writer.WriteNumber(
                "volumeSerialNumber",
                RootIdentity.VolumeSerialNumber);
            writer.WriteString(
                "fileId",
                RootIdentity.FileId);
            writer.WriteString(
                "oldDisplayName",
                OldDisplayName);
            writer.WriteString(
                "newDisplayName",
                NewDisplayName);
            writer.WriteString(
                "oldDescriptorSha256",
                OldDescriptorSha256);
            writer.WriteString(
                "newDescriptorSha256",
                NewDescriptorSha256);
            writer.WriteBase64String(
                "oldDescriptorBytes",
                OldDescriptorBytes);
            writer.WriteBase64String(
                "newDescriptorBytes",
                NewDescriptorBytes);
            writer.WriteString(
                "oldJournalSha256",
                OldJournalSha256);
            writer.WriteString(
                "newJournalSha256",
                NewJournalSha256);
            writer.WriteBase64String(
                "oldJournalBytes",
                OldJournalBytes);
            writer.WriteBase64String(
                "newJournalBytes",
                NewJournalBytes);
            writer.WriteNumber(
                "baseRegistryGeneration",
                BaseRegistryGeneration);
            writer.WriteString(
                "baseRegistrySha256",
                BaseRegistrySha256);
            writer.WriteString(
                "createdAtUtc",
                CreatedAtUtc.ToUniversalTime()
                    .ToString("o"));
            writer.WriteEndObject();
        }
        if (buffer.WrittenCount == 0
            || buffer.WrittenCount > MaximumByteLength)
        {
            throw new InvalidDataException(
                "space.rename.intent_size");
        }
        byte[] result = new byte[
            buffer.WrittenCount + 1];
        buffer.WrittenSpan.CopyTo(result);
        result[^1] = (byte)'\n';
        return result;
    }

    public static ManagedSpaceRenameIntent Deserialize(
        ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length == 0
            || bytes.Length > MaximumByteLength)
        {
            throw new InvalidDataException(
                "space.rename.intent_size");
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(
                bytes,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling =
                        JsonCommentHandling.Disallow,
                    MaxDepth = 2
                });
            JsonElement root = document.RootElement;
            string[] names =
            [
                "schema",
                "schemaVersion",
                "operationId",
                "state",
                "initiatingSpaceId",
                "targetSpaceId",
                "canonicalRoot",
                "volumeSerialNumber",
                "fileId",
                "oldDisplayName",
                "newDisplayName",
                "oldDescriptorSha256",
                "newDescriptorSha256",
                "oldDescriptorBytes",
                "newDescriptorBytes",
                "oldJournalSha256",
                "newJournalSha256",
                "oldJournalBytes",
                "newJournalBytes",
                "baseRegistryGeneration",
                "baseRegistrySha256",
                "createdAtUtc"
            ];
            RequireShape(root, names);
            if (Text(root, "schema")
                    != "tracefold.managed-space-rename-intent"
                || Number(root, "schemaVersion") != 1)
            {
                throw new InvalidDataException(
                    "space.rename.intent_version");
            }
            string stateText = Text(root, "state");
            ManagedSpaceRenameIntentState state =
                stateText switch
                {
                    "prepared" =>
                        ManagedSpaceRenameIntentState.Prepared,
                    "completed" =>
                        ManagedSpaceRenameIntentState.Completed,
                    _ => throw new InvalidDataException(
                        "space.rename.intent_state")
                };
            if (!Guid.TryParseExact(
                    Text(root, "operationId"),
                    "D",
                    out Guid operationId)
                || operationId == Guid.Empty
                || !SpaceId.TryParse(
                    Text(root, "initiatingSpaceId"),
                    out SpaceId initiating)
                || !SpaceId.TryParse(
                    Text(root, "targetSpaceId"),
                    out SpaceId target))
            {
                throw new InvalidDataException(
                    "space.rename.intent_identity");
            }
            JsonElement volume = root.GetProperty(
                "volumeSerialNumber");
            if (volume.ValueKind != JsonValueKind.Number
                || !volume.TryGetUInt64(
                    out ulong volumeSerialNumber)
                || !DateTimeOffset.TryParseExact(
                    Text(root, "createdAtUtc"),
                    "o",
                    System.Globalization.CultureInfo
                        .InvariantCulture,
                    System.Globalization
                        .DateTimeStyles.RoundtripKind,
                    out DateTimeOffset created))
            {
                throw new InvalidDataException(
                    "space.rename.intent_value");
            }
            var result = new ManagedSpaceRenameIntent(
                operationId,
                state,
                initiating,
                target,
                Text(root, "canonicalRoot"),
                new RootIdentity(
                    volumeSerialNumber,
                    Text(root, "fileId")),
                Text(root, "oldDisplayName"),
                Text(root, "newDisplayName"),
                Text(root, "oldDescriptorSha256"),
                Text(root, "newDescriptorSha256"),
                Bytes(root, "oldDescriptorBytes"),
                Bytes(root, "newDescriptorBytes"),
                Text(root, "oldJournalSha256"),
                Text(root, "newJournalSha256"),
                Bytes(root, "oldJournalBytes"),
                Bytes(root, "newJournalBytes"),
                Number(root, "baseRegistryGeneration"),
                Text(root, "baseRegistrySha256"),
                created);
            result.Validate();
            return result;
        }
        catch (Exception exception)
            when (exception is JsonException
                or ArgumentException
                or FormatException
                or InvalidOperationException)
        {
            throw new InvalidDataException(
                "space.rename.intent_invalid",
                exception);
        }
    }

    private void Validate()
    {
        if (OperationId != Guid.Empty
            && InitiatingSpaceId.IsAssigned
            && TargetSpaceId.IsAssigned
            && InitiatingSpaceId != TargetSpaceId
            && Path.IsPathFullyQualified(CanonicalRoot)
            && RootIdentity is not null
            && SpaceDescriptorCodec.Deserialize(
                OldDescriptorBytes).SpaceId
                == TargetSpaceId
            && SpaceDescriptorCodec.Deserialize(
                NewDescriptorBytes).SpaceId
                == TargetSpaceId
            && SpaceDescriptorCodec.Deserialize(
                OldDescriptorBytes).DisplayName
                == OldDisplayName
            && SpaceDescriptorCodec.Deserialize(
                NewDescriptorBytes).DisplayName
                == NewDisplayName
            && OldDescriptorBytes.AsSpan().SequenceEqual(
                SpaceDescriptorCodec.Serialize(
                    new SpaceDescriptor(
                        TargetSpaceId,
                        OldDisplayName)))
            && NewDescriptorBytes.AsSpan().SequenceEqual(
                SpaceDescriptorCodec.Serialize(
                    new SpaceDescriptor(
                        TargetSpaceId,
                        NewDisplayName)))
            && OldDescriptorSha256
                == SpaceDescriptorCodec.ComputeRawSha256(
                    OldDescriptorBytes)
            && NewDescriptorSha256
                == SpaceDescriptorCodec.ComputeRawSha256(
                    NewDescriptorBytes)
            && OldJournalSha256
                == SpaceDescriptorCodec.ComputeRawSha256(
                    OldJournalBytes)
            && NewJournalSha256
                == SpaceDescriptorCodec.ComputeRawSha256(
                    NewJournalBytes)
            && OldJournalBytes.Length is > 0 and <= 4096
            && NewJournalBytes.Length is > 0 and <= 4096
            && BaseRegistryGeneration >= 0
            && BaseRegistrySha256.Length == 64
            && BaseRegistrySha256.All(Uri.IsHexDigit)
            && Enum.IsDefined(State))
        {
            return;
        }
        throw new InvalidDataException(
            "space.rename.intent_binding");
    }

    private static void RequireShape(
        JsonElement root,
        string[] expected)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException(
                "space.rename.intent_object");
        }
        var seen = new HashSet<string>(
            StringComparer.Ordinal);
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (!expected.Contains(
                    property.Name,
                    StringComparer.Ordinal)
                || !seen.Add(property.Name))
            {
                throw new InvalidDataException(
                    "space.rename.intent_properties");
            }
        }
        if (seen.Count != expected.Length)
        {
            throw new InvalidDataException(
                "space.rename.intent_missing");
        }
    }

    private static string Text(
        JsonElement root,
        string name)
    {
        JsonElement value = root.GetProperty(name);
        return value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new InvalidDataException(
                "space.rename.intent_type:" + name);
    }

    private static long Number(
        JsonElement root,
        string name)
    {
        JsonElement value = root.GetProperty(name);
        return value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out long number)
            ? number
            : throw new InvalidDataException(
                "space.rename.intent_type:" + name);
    }

    private static byte[] Bytes(
        JsonElement root,
        string name)
    {
        JsonElement value = root.GetProperty(name);
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException(
                "space.rename.intent_type:" + name);
        }
        try
        {
            return value.GetBytesFromBase64();
        }
        catch (FormatException exception)
        {
            throw new InvalidDataException(
                "space.rename.intent_bytes:" + name,
                exception);
        }
    }

    private static string NormalizeSha256(
        string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        string normalized = value.ToUpperInvariant();
        if (normalized.Length != 64
            || !normalized.All(Uri.IsHexDigit))
        {
            throw new ArgumentException(
                "space.rename.registry_digest",
                nameof(value));
        }
        return normalized;
    }
}
