#if TRACEFOLD_AUTO03_AUDIO_METERING
using System.Text.Json;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Audio;

public sealed class AudioAcceptanceMeterTests
{
    private const string EnvironmentVariable =
        "TRACEFOLD_AUTO03_METERING_FILE";

    [Fact]
    public async Task Same_session_meter_distinguishes_zero_from_add_then_clear_and_play_boundary()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "tracefold-auto03-meter-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(
            directory,
            "AUTO03-AUDIO-METER.jsonl");
        string? prior = Environment.GetEnvironmentVariable(
            EnvironmentVariable);
        Environment.SetEnvironmentVariable(
            EnvironmentVariable,
            path);
        try
        {
            var player = new TestPlayer();
            await using var session = new AudioPlaybackSession(
                new TestAccess(Binding("meter-main")),
                player);
            await WaitForAsync(
                path,
                records => records.Any(
                    record => record.GetProperty("kind")
                        .GetString() == "tick"));
            JsonElement quiet = LastRecord(path);
            Assert.Equal(0, quiet.GetProperty("queueCount").GetInt32());
            Assert.False(quiet.GetProperty("everNonEmpty").GetBoolean());
            Assert.Equal(0, quiet.GetProperty("playCoreRequests").GetInt32());
            Assert.Equal(0, quiet.GetProperty("adapterPlayRequests").GetInt32());
            string zeroSession = quiet.GetProperty("session").GetString()!;
            string emptyDigest = quiet.GetProperty("queueDigest").GetString()!;

            AudioQueueEntry entry = Entry("meter-entry");
            var token = TestContext.Current.CancellationToken;
            await session.SetQueueAsync([entry], entry.EntryId, token);
            await session.SetQueueAsync([], null, token);
            await WaitForAsync(
                path,
                records => records.Any(
                    record => record.GetProperty("session")
                        .GetString() == zeroSession
                        && record.GetProperty("kind").GetString() == "state"
                        && record.GetProperty("queueCount").GetInt32() == 0
                        && record.GetProperty("queueRevision").GetInt64() > quiet
                            .GetProperty("queueRevision").GetInt64()));
            JsonElement cleared = LastRecord(path);
            Assert.Equal(0, cleared.GetProperty("queueCount").GetInt32());
            Assert.True(cleared.GetProperty("everNonEmpty").GetBoolean());
            Assert.Equal(1, cleared.GetProperty("maxQueueCount").GetInt32());
            Assert.True(cleared.GetProperty("queueRevision").GetInt64()
                > quiet.GetProperty("queueRevision").GetInt64());
            Assert.Equal(emptyDigest, cleared.GetProperty("queueDigest").GetString());
            Assert.Equal(0, cleared.GetProperty("playCoreRequests").GetInt32());
            Assert.Equal(0, cleared.GetProperty("adapterPlayRequests").GetInt32());

            await session.SetQueueAsync([entry], entry.EntryId, token);
            await session.PlayAsync(token);
            await WaitForAsync(
                path,
                records => records.Any(
                    record => record.GetProperty("session")
                        .GetString() == zeroSession
                        && record.GetProperty("kind").GetString() == "adapter_play_return"));
            JsonElement played = LastRecord(path);
            Assert.Equal(1, played.GetProperty("playCoreRequests").GetInt32());
            Assert.Equal(1, played.GetProperty("prepareRequests").GetInt32());
            Assert.Equal(1, played.GetProperty("adapterPlayRequests").GetInt32());
            Assert.Equal(1, played.GetProperty("adapterPlayReturns").GetInt32());
            Assert.Equal(1, player.PlayCalls);
            Assert.Equal("Playing", played.GetProperty("state").GetString());
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                EnvironmentVariable,
                prior);
        }
    }

    [Fact]
    public async Task Meter_preserves_restored_progress_unknown_live_position_and_selection_semantics()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "tracefold-auto03-meter-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(
            directory,
            "AUTO03-AUDIO-METER.jsonl");
        string? prior = Environment.GetEnvironmentVariable(
            EnvironmentVariable);
        Environment.SetEnvironmentVariable(
            EnvironmentVariable,
            path);
        try
        {
            AudioSpaceBinding binding = Binding("meter-restore");
            AudioQueueEntry alpha = Entry(
                "alpha-entry",
                "70000000-0000-0000-0000-000000000001");
            AudioQueueEntry beta = Entry(
                "beta-entry",
                "70000000-0000-0000-0000-000000000002");
            var progress =
                new Dictionary<Guid, AudioSavedProgress>
                {
                    [alpha.EntryId] = new(
                        new AudioSourceVersion(
                            alpha.Asset.AssetId,
                            1,
                            new string('A', 64),
                            5_292_164),
                        TimeSpan.FromSeconds(1.84),
                        TimeSpan.FromSeconds(60),
                        Completed: false)
                };
            var snapshot = new AudioQueueSnapshot(
                binding,
                [alpha, beta],
                alpha.EntryId,
                progress);
            var player = new TestPlayer();
            await using var session = new AudioPlaybackSession(
                new TestAccess(binding),
                player);
            var token = TestContext.Current.CancellationToken;
            await session.RestoreAsync(snapshot, token);
            await WaitForAsync(
                path,
                records => records.Any(
                    record => record.GetProperty("kind").GetString() == "state"
                        && record.GetProperty("queueCount").GetInt32() == 2));
            JsonElement restored = LastRecord(path);
            string sessionToken = restored.GetProperty("session").GetString()!;
            Assert.Equal("Paused", restored.GetProperty("state").GetString());
            Assert.Equal(alpha.EntryId.ToString("D"), restored.GetProperty("currentEntryId").GetString());
            Assert.Equal(alpha.Asset.AssetId.ToString("D"), restored.GetProperty("currentAssetId").GetString());
            Assert.False(restored.GetProperty("positionKnown").GetBoolean());
            Assert.Equal(JsonValueKind.Null, restored.GetProperty("positionTicks").ValueKind);
            Assert.Equal(TimeSpan.FromSeconds(1.84).Ticks, restored.GetProperty("progressPositionTicks").GetInt64());
            Assert.Equal(TimeSpan.FromSeconds(60).Ticks, restored.GetProperty("progressDurationTicks").GetInt64());
            Assert.False(restored.GetProperty("progressCompleted").GetBoolean());
            long revision = restored.GetProperty("queueRevision").GetInt64();
            string digest = restored.GetProperty("queueDigest").GetString()!;
            DateTimeOffset actionStarted = DateTimeOffset.UtcNow;

            await session.SelectAsync(beta.EntryId, play: false, token);
            await WaitForAsync(
                path,
                records => records.Any(
                    record => record.GetProperty("session").GetString() == sessionToken
                        && record.GetProperty("queueRevision").GetInt64() > revision));
            JsonElement selected = LastRecord(path);
            Assert.True(selected.GetProperty("queueRevision").GetInt64() > revision);
            Assert.Equal(digest, selected.GetProperty("queueDigest").GetString());
            Assert.Equal(beta.EntryId.ToString("D"), selected.GetProperty("currentEntryId").GetString());
            Assert.Equal("Paused", selected.GetProperty("state").GetString());
            Assert.Equal(0, selected.GetProperty("playCoreRequests").GetInt32());
            Assert.Equal(0, selected.GetProperty("adapterPlayRequests").GetInt32());
            Assert.True(DateTimeOffset.Parse(selected.GetProperty("recordedAtUtc").GetString()!) >= actionStarted.AddSeconds(-1));
            Assert.Equal(0, player.PlayCalls);
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                EnvironmentVariable,
                prior);
        }
    }

    [Fact]
    public async Task Unavailable_meter_path_never_blocks_playback()
    {
        string? prior = Environment.GetEnvironmentVariable(
            EnvironmentVariable);
        Environment.SetEnvironmentVariable(
            EnvironmentVariable,
            Path.Combine(
                Path.GetTempPath(),
                "missing-auto03-meter-" + Guid.NewGuid().ToString("N"),
                "AUTO03-AUDIO-METER.jsonl"));
        try
        {
            var player = new TestPlayer();
            await using var session = new AudioPlaybackSession(
                new TestAccess(Binding("meter-unavailable")),
                player);
            AudioQueueEntry entry = Entry("meter-unavailable-entry");
            var token = TestContext.Current.CancellationToken;
            await session.SetQueueAsync([entry], entry.EntryId, token);
            await session.PlayAsync(token);
            Assert.Equal("Playing", session.GetState().State.ToString());
            Assert.Equal(1, player.PlayCalls);
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                EnvironmentVariable,
                prior);
        }
    }

    private static async Task WaitForAsync(
        string path,
        Func<List<JsonElement>, bool> condition)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (File.Exists(path))
            {
                try
                {
                    using FileStream stream = new(
                        path,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    var records = new List<JsonElement>();
                    string? line;
                    while ((line = await reader.ReadLineAsync()) is not null)
                    {
                        if (line.Length != 0)
                        {
                            records.Add(JsonDocument.Parse(line).RootElement.Clone());
                        }
                    }

                    if (condition(records))
                    {
                        return;
                    }
                }
                catch (IOException)
                {
                }
                catch (JsonException)
                {
                }
            }

            await Task.Delay(40);
        }

        throw new TimeoutException("Expected meter record was not observed.");
    }

    private static JsonElement LastRecord(string path)
    {
        using FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        JsonElement? last = null;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length != 0)
            {
                last = JsonDocument.Parse(line).RootElement.Clone();
            }
        }

        return last ?? throw new InvalidOperationException("No records.");
    }

    private static AudioSpaceBinding Binding(string name) =>
        new(
            WriterSessionReference.ForLegacy(
                new LegacyOwnerInstanceId(Guid.NewGuid()),
                Guid.NewGuid(),
                Guid.NewGuid()),
            new RootIdentity(1, "00000000000000000000000000000001"),
            Path.Combine(Path.GetTempPath(), "auto03-meter.db"),
            Path.Combine(Path.GetTempPath(), "auto03-meter-library"));

    private static AudioQueueEntry Entry(
        string name,
        string? asset = null) =>
        new(
            Guid.NewGuid(),
            new AudioAssetReference(
                asset is null ? Guid.NewGuid() : Guid.Parse(asset),
                1));

    private sealed class TestAccess(AudioSpaceBinding binding) :
        IAudioSourceAccess
    {
        public AudioSpaceBinding Binding { get; } = binding;

        public Task<IAudioSourceLease> OpenAsync(
            AudioAssetReference asset,
            CancellationToken cancellationToken) =>
            Task.FromResult<IAudioSourceLease>(
                new Lease(Binding, asset));
    }

    private sealed class Lease : IAudioSourceLease
    {
        private readonly MemoryStream _stream =
            new(new byte[16], writable: false);
        public Lease(
            AudioSpaceBinding binding,
            AudioAssetReference asset)
        {
            Binding = binding;
            Version = new(
                asset.AssetId,
                asset.ExpectedMetadataVersion,
                new string('B', 64),
                _stream.Length);
        }
        public AudioSpaceBinding Binding { get; }
        public AudioSourceVersion Version { get; }
        public Stream Content => _stream;
        public string? ContentType => "audio/wav";
        public ValueTask DisposeAsync()
        {
            _stream.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TestPlayer : IAudioPlaybackAdapter
    {
        private Guid _playbackId;
        public event Action<AudioPlaybackObservation>? PlaybackChanged;
        public int PlayCalls { get; private set; }
        public Task<AudioPlaybackObservation> PrepareAsync(
            Guid playbackId,
            IAudioSourceLease source,
            TimeSpan? resumePosition,
            CancellationToken cancellationToken)
        {
            _playbackId = playbackId;
            return Task.FromResult(
                new AudioPlaybackObservation(
                    playbackId,
                    AudioPlaybackState.Paused,
                    resumePosition,
                    TimeSpan.FromSeconds(60)));
        }
        public Task<AudioPlaybackObservation> PlayAsync(
            Guid playbackId,
            CancellationToken cancellationToken)
        {
            PlayCalls++;
            var observation = new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Playing,
                TimeSpan.Zero,
                TimeSpan.FromSeconds(60));
            PlaybackChanged?.Invoke(observation);
            return Task.FromResult(observation);
        }
        public Task<AudioPlaybackObservation> PauseAsync(
            Guid playbackId,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                new AudioPlaybackObservation(
                    playbackId,
                    AudioPlaybackState.Paused,
                    null,
                    TimeSpan.FromSeconds(60)));
        public Task StopAsync(
            CancellationToken cancellationToken) =>
            Task.CompletedTask;
        public Task<AudioPlaybackObservation> SeekAsync(
            Guid playbackId,
            TimeSpan position,
            CancellationToken cancellationToken) =>
            Task.FromResult(
                new AudioPlaybackObservation(
                    playbackId,
                    AudioPlaybackState.Paused,
                    position,
                    TimeSpan.FromSeconds(60)));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
#endif
