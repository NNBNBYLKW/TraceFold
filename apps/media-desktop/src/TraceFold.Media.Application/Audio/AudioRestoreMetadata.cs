using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace TraceFold.Media.Application.Audio;

public sealed record AudioRestoreRebindResult(AudioPersistentSnapshot Snapshot, IReadOnlyList<Guid> BlockedEntryIds);

/// <summary>
/// Pure metadata conversion, never an access grant. The backup owner calls this
/// only from its verified successful target-restore flow, using the real target
/// binding and target DB asset/version map, verifies the original source-key
/// provenance, then persists under that actual owner.
/// Source opening still requires the current admitted accessor and its CAS/hash checks.
/// </summary>
public static class AudioRestoreMetadata
{
    public static AudioRestoreRebindResult Rebind(AudioPersistentSnapshot original, AudioSpaceBinding target,
        IReadOnlyDictionary<Guid, AudioSourceVersion> restoredAssets)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(restoredAssets);
        if (!AudioPersistentSnapshot.SupportsSchema(original.SchemaVersion) || original.Space is null
            || !Enum.IsDefined(original.RepeatMode)) throw new AudioException(AudioErrorCode.StateInvalid);
        int count = original.Entries.Count;
        if (count is < 0 or > AudioPlaybackSession.MaximumQueueEntries
            || original.Progress.Count < 0 || original.Progress.Count > count
            || original.BlockedEntries?.Count < 0 || original.BlockedEntries?.Count > count
            || original.SchemaVersion == 1 && original.BlockedEntries is { Count: > 0 })
            throw new AudioException(AudioErrorCode.StateInvalid);
        var entries = new List<AudioQueueEntry>(count);
        var entryIds = new HashSet<Guid>();
        var progress = new Dictionary<Guid, AudioSavedProgress>();
        var blocked = new Dictionary<Guid, string>();
        for (int index = 0; index < count; index++)
        {
            AudioQueueEntry entry = original.Entries[index];
            if (entry is null || entry.Asset is null || entry.EntryId == Guid.Empty || !entryIds.Add(entry.EntryId))
                throw new AudioException(AudioErrorCode.StateInvalid);
            entries.Add(entry);
            if (original.Progress.TryGetValue(entry.EntryId, out AudioSavedProgress? saved))
            {
                if (saved is null || saved.Source is null || saved.Source.AssetId != entry.Asset.AssetId
                    || saved.Position < TimeSpan.Zero || saved.Duration < TimeSpan.Zero
                    || saved.Duration is TimeSpan duration && saved.Position > duration)
                    throw new AudioException(AudioErrorCode.StateInvalid);
                progress.Add(entry.EntryId, saved);
            }
            if (original.BlockedEntries is { } originalBlocked
                && originalBlocked.TryGetValue(entry.EntryId, out string? reason))
            {
                if (!ValidReason(reason)) throw new AudioException(AudioErrorCode.StateInvalid);
                blocked.Add(entry.EntryId, reason!);
            }
        }
        if (progress.Count != original.Progress.Count || blocked.Count != (original.BlockedEntries?.Count ?? 0)
            || original.CurrentEntryId is Guid selected && !entryIds.Contains(selected)
            || original.PlaybackOrder.Count != count) throw new AudioException(AudioErrorCode.StateInvalid);
        var order = new Guid[count];
        var remaining = new HashSet<Guid>(entryIds);
        for (int index = 0; index < count; index++)
        {
            Guid id = original.PlaybackOrder[index];
            if (!remaining.Remove(id) || !original.Shuffle && id != entries[index].EntryId)
                throw new AudioException(AudioErrorCode.StateInvalid);
            order[index] = id;
        }
        // Many queue entries may reference one asset. Distinct old assets must
        // not silently collapse to the same target without a separate user decision.
        var targets = new Dictionary<Guid, Guid>();
        var ambiguous = new HashSet<Guid>();
        foreach (Guid oldId in entries.Select(entry => entry.Asset.AssetId).Distinct())
            if (restoredAssets.TryGetValue(oldId, out AudioSourceVersion? mapped) && mapped is not null)
            {
                if (targets.TryGetValue(mapped.AssetId, out Guid prior) && prior != oldId)
                { ambiguous.Add(prior); ambiguous.Add(oldId); }
                else targets[mapped.AssetId] = oldId;
            }
        for (int index = 0; index < count; index++)
        {
            AudioQueueEntry entry = entries[index];
            if (ambiguous.Contains(entry.Asset.AssetId)
                || !restoredAssets.TryGetValue(entry.Asset.AssetId, out AudioSourceVersion? mapped) || mapped is null)
            {
                blocked.TryAdd(entry.EntryId, AudioErrorCode.RestoreUnmapped);
                continue; // Preserve unmapped references and historical positions as Blocked metadata.
            }
            entries[index] = entry with { Asset = new(mapped.AssetId, mapped.MetadataVersion) };
            bool sameContent = true;
            if (progress.TryGetValue(entry.EntryId, out AudioSavedProgress? saved))
            {
                sameContent = saved.Source.SourceSha256 == mapped.SourceSha256
                    && saved.Source.SourceLength == mapped.SourceLength;
                // Remap the asset token while preserving the historical content
                // identity. Different target bytes can never consume this position.
                var resumeIdentity = new AudioSourceVersion(mapped.AssetId, mapped.MetadataVersion,
                    saved.Source.SourceSha256, saved.Source.SourceLength);
                progress[entry.EntryId] = saved with { Source = resumeIdentity };
            }
            if (!sameContent) blocked[entry.EntryId] = AudioErrorCode.RestoreSourceChanged;
            else if (blocked.TryGetValue(entry.EntryId, out string? reason)
                && reason is AudioErrorCode.RestoreUnmapped or AudioErrorCode.RestoreSourceChanged)
                blocked.Remove(entry.EntryId);
        }
        AudioPersistentSnapshot rebound = original with
        {
            SchemaVersion = AudioPersistentSnapshot.CurrentSchemaVersion,
            Space = AudioPersistentSpaceKey.FromBinding(target),
            Entries = Array.AsReadOnly(entries.ToArray()), PlaybackOrder = Array.AsReadOnly(order),
            Progress = new ReadOnlyDictionary<Guid, AudioSavedProgress>(progress),
            BlockedEntries = new ReadOnlyDictionary<Guid, string>(blocked)
        };
        return new(rebound, Array.AsReadOnly(entries.Where(entry => blocked.ContainsKey(entry.EntryId))
            .Select(entry => entry.EntryId).ToArray()));
    }

    internal static bool ValidReason([NotNullWhen(true)] string? reason) => !string.IsNullOrWhiteSpace(reason)
        && reason.Length <= 128 && reason.StartsWith("audio.", StringComparison.Ordinal)
        && reason.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-');
}
