using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TraceFold.Media.Application.Audio;

namespace TraceFold.Media.Infrastructure.Audio;

/// <summary>Bounded metadata only. It cannot recreate a live session/use, open a file, or authorize a new root.</summary>
public static class AudioStateCodec
{
    public const int MaximumEntries = 512;
    public const int MaximumPayloadBytes = 524288;
    public const string InvalidStateCode = "audio.persistence_invalid_state";
    public const string RestoreMappingRequiredCode = "audio.persistence_restore_mapping_required";
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 16
    };

    public static string Encode(AudioPersistentSnapshot snapshot, AudioSpaceBinding actualBinding)
    {
        ArgumentNullException.ThrowIfNull(actualBinding);
        AudioPersistentSnapshot safe = Freeze(snapshot);
        if (!safe.Space.Matches(actualBinding)) throw new AudioException(RestoreMappingRequiredCode);
        string payload = JsonSerializer.Serialize(safe with { SchemaVersion = AudioPersistentSnapshot.CurrentSchemaVersion }, Options);
        if (Encoding.UTF8.GetByteCount(payload) > MaximumPayloadBytes) throw Invalid();
        return payload;
    }

    public static AudioPersistentSnapshot Decode(string payload, AudioSpaceBinding actualBinding)
    {
        ArgumentNullException.ThrowIfNull(actualBinding);
        AudioPersistentSnapshot snapshot = DecodeMetadata(payload);
        if (!snapshot.Space.Matches(actualBinding)) throw new AudioException(RestoreMappingRequiredCode);
        return snapshot;
    }

    // Data-only seam for the separately trusted D1 plan/result mapper. No I/O,
    // key rewrite or grant here; the actual target host/store still verifies its own binding.
    internal static AudioPersistentSnapshot DecodeMetadata(string payload)
    {
        if (string.IsNullOrEmpty(payload) || payload.Length > MaximumPayloadBytes
            || Encoding.UTF8.GetByteCount(payload) > MaximumPayloadBytes) throw Invalid();
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 16 });
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out JsonElement schemaElement)
                || !schemaElement.TryGetInt32(out int schema) || !AudioPersistentSnapshot.SupportsSchema(schema)) throw Invalid();
            bool hasBlocked = root.TryGetProperty("blockedEntries", out JsonElement blocked);
            if (schema >= 2 && !hasBlocked) throw Invalid();
            Fields(root, hasBlocked
                ? ["schemaVersion", "space", "entries", "currentEntryId", "progress", "repeatMode", "shuffle", "playbackOrder", "blockedEntries"]
                : ["schemaVersion", "space", "entries", "currentEntryId", "progress", "repeatMode", "shuffle", "playbackOrder"]);
            JsonElement space = root.GetProperty("space");
            Fields(space, ["kind", "managedSpaceId", "dataRootIdentity", "databasePath", "libraryRoot"]);
            Fields(space.GetProperty("dataRootIdentity"), ["volumeSerialNumber", "fileId"]);
            JsonElement entries = root.GetProperty("entries");
            if (entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() > MaximumEntries) throw Invalid();
            foreach (JsonElement entry in entries.EnumerateArray())
            {
                Fields(entry, ["entryId", "asset"]);
                Fields(entry.GetProperty("asset"), ["assetId", "expectedMetadataVersion"]);
            }
            JsonElement progress = root.GetProperty("progress");
            if (progress.ValueKind != JsonValueKind.Object) throw Invalid();
            var keys = new HashSet<Guid>();
            foreach (JsonProperty property in progress.EnumerateObject())
            {
                if (keys.Count >= MaximumEntries || !Guid.TryParseExact(property.Name, "D", out Guid key)
                    || property.Name != key.ToString("D") || !keys.Add(key)) throw Invalid();
                Fields(property.Value, ["source", "position", "duration", "completed"]);
                Fields(property.Value.GetProperty("source"), ["assetId", "metadataVersion", "sourceSha256", "sourceLength"]);
            }
            JsonElement order = root.GetProperty("playbackOrder");
            if (order.ValueKind != JsonValueKind.Array || order.GetArrayLength() > MaximumEntries) throw Invalid();
            if (hasBlocked && blocked.ValueKind != JsonValueKind.Null)
            {
                if (blocked.ValueKind != JsonValueKind.Object) throw Invalid();
                var blockedIds = new HashSet<Guid>();
                foreach (JsonProperty property in blocked.EnumerateObject())
                    if (blockedIds.Count >= MaximumEntries || !Guid.TryParseExact(property.Name, "D", out Guid id)
                        || property.Name != id.ToString("D") || !blockedIds.Add(id)
                        || property.Value.ValueKind != JsonValueKind.String) throw Invalid();
            }
            return Freeze(JsonSerializer.Deserialize<AudioPersistentSnapshot>(payload, Options) ?? throw Invalid());
        }
        catch (AudioException) { throw; }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException
            or FormatException or OverflowException)
        { throw new AudioException(InvalidStateCode, error); }
    }

    private static AudioPersistentSnapshot Freeze(AudioPersistentSnapshot snapshot)
    {
        if (snapshot is null || !AudioPersistentSnapshot.SupportsSchema(snapshot.SchemaVersion) || snapshot.Space is null
            || snapshot.Entries is null || snapshot.Progress is null || snapshot.PlaybackOrder is null
            || snapshot.Entries.Count > MaximumEntries || snapshot.Progress.Count > MaximumEntries
            || snapshot.PlaybackOrder.Count != snapshot.Entries.Count || !Enum.IsDefined(snapshot.RepeatMode)) throw Invalid();
        var entries = new AudioQueueEntry[snapshot.Entries.Count];
        var ids = new Dictionary<Guid, AudioQueueEntry>();
        for (int i = 0; i < entries.Length; i++)
        {
            AudioQueueEntry entry = snapshot.Entries[i];
            if (entry is null || entry.EntryId == Guid.Empty || entry.Asset is null || !ids.TryAdd(entry.EntryId, entry))
                throw Invalid();
            entries[i] = entry;
        }
        if (snapshot.CurrentEntryId is Guid current && !ids.ContainsKey(current)) throw Invalid();
        var order = new Guid[entries.Length];
        var ordered = new HashSet<Guid>();
        for (int i = 0; i < order.Length; i++)
        {
            order[i] = snapshot.PlaybackOrder[i];
            if (!ids.ContainsKey(order[i]) || !ordered.Add(order[i])) throw Invalid();
        }
        var progress = new Dictionary<Guid, AudioSavedProgress>();
        foreach ((Guid key, AudioSavedProgress saved) in snapshot.Progress)
        {
            if (progress.Count >= MaximumEntries || saved is null || saved.Source is null
                || !ids.TryGetValue(key, out AudioQueueEntry? entry) || saved.Source.AssetId != entry.Asset.AssetId
                || saved.Position < TimeSpan.Zero || saved.Duration is TimeSpan duration
                    && (duration < TimeSpan.Zero || saved.Position > duration) || !progress.TryAdd(key, saved)) throw Invalid();
        }
        var blocked = new Dictionary<Guid, string>();
        if (snapshot.BlockedEntries is not null)
            foreach ((Guid key, string reason) in snapshot.BlockedEntries)
            {
                if (snapshot.SchemaVersion == 1 || blocked.Count >= MaximumEntries || !ids.ContainsKey(key)
                    || string.IsNullOrWhiteSpace(reason) || reason.Length > 128 || !reason.StartsWith("audio.", StringComparison.Ordinal)
                    || reason.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-'))
                    || !blocked.TryAdd(key, reason)) throw Invalid();
            }
        // Old measured progress is kept as versioned evidence; Open compares its
        // version/SHA/length before resume, never applies it to changed content.
        return snapshot with { Entries = Array.AsReadOnly(entries), PlaybackOrder = Array.AsReadOnly(order),
            Progress = new ReadOnlyDictionary<Guid, AudioSavedProgress>(progress),
            BlockedEntries = new ReadOnlyDictionary<Guid, string>(blocked) };
    }

    private static void Fields(JsonElement element, string[] required)
    {
        if (element.ValueKind != JsonValueKind.Object) throw Invalid();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
            if (!names.Add(property.Name) || !required.Contains(property.Name, StringComparer.Ordinal)) throw Invalid();
        if (names.Count != required.Length) throw Invalid();
    }
    private static AudioException Invalid() => new(InvalidStateCode);
}
