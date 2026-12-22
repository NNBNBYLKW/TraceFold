using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Audio;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Audio;

/// <summary>Pure literals/JSON/memory only. No constructor/discovery/FS/DB/SID/player effects.</summary>
public sealed class AudioStateCodecTests
{
    [Fact]
    public void Roundtrip_keeps_one_queue_entry_order_and_versioned_progress_without_a_live_tuple()
    {
        AudioSpaceBinding binding = Binding();
        AudioPersistentSnapshot state = Snapshot(binding);
        string json = AudioStateCodec.Encode(state, binding);
        AudioPersistentSnapshot restored = AudioStateCodec.Decode(json, binding);
        Assert.Equal(state.Space, restored.Space);
        Assert.Equal(state.Entries, restored.Entries);
        Assert.Equal(state.PlaybackOrder, restored.PlaybackOrder);
        Assert.Equal(state.Progress, restored.Progress);
        Assert.Equal(AudioRepeatMode.All, restored.RepeatMode);
        Assert.True(restored.Shuffle);
        Assert.DoesNotContain("\"session\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("processEpoch", json, StringComparison.Ordinal);
        Assert.DoesNotContain("leaseId", json, StringComparison.Ordinal);
        Assert.DoesNotContain(binding.Session.ProcessEpoch.ToString("D"), json, StringComparison.Ordinal);
    }

    [Fact]
    public void Stable_key_allows_a_new_epoch_as_metadata_but_does_not_recreate_the_old_session()
    {
        AudioSpaceBinding original = Binding();
        AudioSpaceBinding current = Binding(lease: "44444444-4444-4444-4444-444444444444");
        Assert.False(original.Matches(current));
        AudioPersistentSnapshot restored = AudioStateCodec.Decode(AudioStateCodec.Encode(Snapshot(original), original), current);
        Assert.True(restored.Space.Matches(current));
        Assert.Equal(WriterOwnerKind.Legacy, restored.Space.Kind);
        Assert.Null(restored.Space.ManagedSpaceId);
    }

    [Fact]
    public void Different_root_requires_trusted_restore_mapping_instead_of_silently_rekeying()
    {
        AudioSpaceBinding source = Binding();
        string json = AudioStateCodec.Encode(Snapshot(source), source);
        AudioSpaceBinding target = Binding(rootFileId: "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB");
        Assert.Equal(AudioStateCodec.RestoreMappingRequiredCode, Assert.Throws<AudioException>(() =>
            AudioStateCodec.Decode(json, target)).Code);
        Assert.Equal(source.DataRootIdentity, AudioStateCodec.DecodeMetadata(json).Space.DataRootIdentity);
    }

    [Theory]
    [InlineData("\"schemaVersion\":2", "\"schemaVersion\":3")]
    [InlineData("\"schemaVersion\":2,", "\"schemaVersion\":2,\"schemaVersion\":2,")]
    [InlineData("\"schemaVersion\":2,", "\"schemaVersion\":2,\"session\":{},")]
    [InlineData("\"position\":\"00:00:03\",", "")]
    public void Unknown_duplicate_or_missing_required_metadata_is_rejected(string before, string after)
    {
        AudioSpaceBinding binding = Binding();
        string json = AudioStateCodec.Encode(Snapshot(binding), binding);
        Assert.Contains(before, json, StringComparison.Ordinal);
        Assert.Equal(AudioStateCodec.InvalidStateCode, Assert.Throws<AudioException>(() =>
            AudioStateCodec.Decode(json.Replace(before, after, StringComparison.Ordinal), binding)).Code);
    }

    [Fact]
    public void Duplicate_entry_identity_is_invalid_while_duplicate_assets_remain_legal()
    {
        AudioSpaceBinding binding = Binding();
        AudioPersistentSnapshot state = Snapshot(binding);
        Assert.Equal(state.Entries[0].Asset, state.Entries[1].Asset);
        Assert.NotEqual(state.Entries[0].EntryId, state.Entries[1].EntryId);
        Assert.Equal(AudioStateCodec.InvalidStateCode, Assert.Throws<AudioException>(() =>
            AudioStateCodec.Encode(state with { Entries = [state.Entries[0], state.Entries[0]] }, binding)).Code);
    }

    [Fact]
    public void Playback_order_must_be_a_permutation_and_progress_must_belong_to_its_entry_asset()
    {
        AudioSpaceBinding binding = Binding();
        AudioPersistentSnapshot state = Snapshot(binding);
        Assert.Throws<AudioException>(() => AudioStateCodec.Encode(state with
            { PlaybackOrder = [state.Entries[0].EntryId, state.Entries[0].EntryId] }, binding));
        var wrong = new AudioSavedProgress(new AudioSourceVersion(Guid.Parse("99999999-9999-9999-9999-999999999999"),
            3, new string('A', 64), 4), TimeSpan.Zero, null, false);
        Assert.Throws<AudioException>(() => AudioStateCodec.Encode(state with
            { Progress = new Dictionary<Guid, AudioSavedProgress> { [state.Entries[0].EntryId] = wrong } }, binding));
    }

    [Fact]
    public void Payload_is_bounded_before_parsing_and_input_collections_are_frozen()
    {
        AudioSpaceBinding binding = Binding();
        Assert.Throws<AudioException>(() => AudioStateCodec.Decode(new string(' ', AudioStateCodec.MaximumPayloadBytes + 1), binding));
        AudioPersistentSnapshot state = Snapshot(binding);
        AudioPersistentSnapshot copy = AudioStateCodec.Decode(AudioStateCodec.Encode(state, binding), binding);
        Assert.IsAssignableFrom<IList<AudioQueueEntry>>(copy.Entries);
        Assert.Throws<NotSupportedException>(() => ((IList<AudioQueueEntry>)copy.Entries).Clear());
    }

    private static AudioSpaceBinding Binding(string lease = "33333333-3333-3333-3333-333333333333",
        string rootFileId = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA") => new(
        WriterSessionReference.ForLegacy(new LegacyOwnerInstanceId(Guid.Parse("11111111-1111-1111-1111-111111111111")),
            Guid.Parse("22222222-2222-2222-2222-222222222222"), Guid.Parse(lease)), new RootIdentity(7, rootFileId),
        @"T:\owned\data\media-desktop.db", @"T:\owned\data\library");

    private static AudioPersistentSnapshot Snapshot(AudioSpaceBinding binding)
    {
        var asset = new AudioAssetReference(Guid.Parse("55555555-5555-5555-5555-555555555555"), 3);
        var first = new AudioQueueEntry(Guid.Parse("66666666-6666-6666-6666-666666666666"), asset);
        var second = new AudioQueueEntry(Guid.Parse("77777777-7777-7777-7777-777777777777"), asset);
        return new AudioPersistentSnapshot(1, AudioPersistentSpaceKey.FromBinding(binding), [first, second], first.EntryId,
            new Dictionary<Guid, AudioSavedProgress> { [first.EntryId] = new(new AudioSourceVersion(asset.AssetId, 3,
                new string('A', 64), 4), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(10), false) },
            AudioRepeatMode.All, true, [second.EntryId, first.EntryId]);
    }
}
