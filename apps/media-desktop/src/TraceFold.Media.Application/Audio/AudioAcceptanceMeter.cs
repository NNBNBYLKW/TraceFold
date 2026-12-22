#if TRACEFOLD_AUTO03_AUDIO_METERING
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TraceFold.Media.Application.Audio;

/// <summary>
/// Isolated AUTO-03 test-build only. It observes the existing session without
/// calling source, store, transport, volume or playback operations.
/// </summary>
internal sealed class AudioAcceptanceMeter
{
    internal const string EnvironmentVariable =
        "TRACEFOLD_AUTO03_METERING_FILE";
    internal const string Schema = "tracefold.auto03.audio-meter.v1";
    private const string RequiredFileName = "AUTO03-AUDIO-METER.jsonl";
    private static readonly object SinkSync = new();
    private static readonly int ProcessId =
        Environment.ProcessId;
    private static Stream? _sink;
    private static string? _sinkPath;
    private static string? _unavailablePath;
    private static long _sequence;

    private readonly AudioPlaybackSession _session;
    private readonly object _gate = new();
    private readonly string _sessionToken =
        Guid.NewGuid().ToString("D");
    private readonly Timer _timer;
    private long _prepareRequests;
    private long _playCoreRequests;
    private long _adapterPlayRequests;
    private long _adapterPlayReturns;
    private long _stopRequests;
    private long _maxQueueCount;
    private long _maxQueueRevision;
    private bool _everNonEmpty;
    private int _completed;

    private AudioAcceptanceMeter(AudioPlaybackSession session)
    {
        _session = session;
        _session.StateChanged += OnSessionStateChanged;
        Emit("attach");
        _timer = new Timer(
            static state => ((AudioAcceptanceMeter)state!).Tick(),
            this,
            dueTime: 250,
            period: 250);
    }

    internal static AudioAcceptanceMeter? TryAttach(
        AudioPlaybackSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!EnsureSink())
        {
            return null;
        }

        try
        {
            return new AudioAcceptanceMeter(session);
        }
        catch
        {
            return null;
        }
    }

    private static bool EnsureSink()
    {
        lock (SinkSync)
        {
            try
            {
                string? path = Environment.GetEnvironmentVariable(
                    EnvironmentVariable);
                if (string.IsNullOrWhiteSpace(path)
                    || !Path.IsPathFullyQualified(path)
                    || !StringComparer.OrdinalIgnoreCase.Equals(
                        Path.GetFileName(path),
                        RequiredFileName))
                {
                    return false;
                }

                string fullPath = Path.GetFullPath(path);
                string? directory = Path.GetDirectoryName(fullPath);
                if (directory is null
                    || !Directory.Exists(directory))
                {
                    return false;
                }

                if (_sink is not null
                    && StringComparer.OrdinalIgnoreCase.Equals(
                        _sinkPath,
                        fullPath))
                {
                    return true;
                }

                if (StringComparer.OrdinalIgnoreCase.Equals(
                        _unavailablePath,
                        fullPath))
                {
                    return false;
                }

                _sink?.Dispose();
                _sink = null;
                _sinkPath = null;
                _unavailablePath = null;
                _sink = new FileStream(
                    fullPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 4096,
                    FileOptions.SequentialScan);
                _sinkPath = fullPath;
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    internal void RecordPrepareEntered()
    {
        lock (_gate)
        {
            _prepareRequests++;
            EmitWhileLocked("prepare_request");
        }
    }

    internal void RecordPlayCoreEntered()
    {
        lock (_gate)
        {
            _playCoreRequests++;
            EmitWhileLocked("play_core_enter");
        }
    }

    internal void RecordAdapterPlayEntered()
    {
        lock (_gate)
        {
            _adapterPlayRequests++;
            EmitWhileLocked("adapter_play_enter");
        }
    }

    internal void RecordAdapterPlayReturned()
    {
        lock (_gate)
        {
            _adapterPlayReturns++;
            EmitWhileLocked("adapter_play_return");
        }
    }

    internal void RecordStopEntered()
    {
        lock (_gate)
        {
            _stopRequests++;
            EmitWhileLocked("stop_request");
        }
    }

    internal void Complete()
    {
        if (Interlocked.Exchange(ref _completed, 1) != 0)
        {
            return;
        }

        try
        {
            _session.StateChanged -= OnSessionStateChanged;
        }
        catch
        {
        }

        try
        {
            _timer.Dispose();
        }
        catch
        {
        }

        Emit("closed");
    }

    private void OnSessionStateChanged() =>
        Emit("state");

    private void Tick()
    {
        if (Volatile.Read(ref _completed) != 0)
        {
            return;
        }

        Emit("tick");
    }

    private void Emit(string kind)
    {
        try
        {
            lock (_gate)
            {
                EmitWhileLocked(kind);
            }
        }
        catch
        {
            // Meter failures never alter playback, persistence or lifecycle.
        }
    }

    private void EmitWhileLocked(string kind)
    {
        try
        {
            if (_completed != 0
                && !StringComparer.Ordinal.Equals(kind, "closed"))
            {
                return;
            }

            AudioSessionState state = _session.GetState();
            _maxQueueCount = Math.Max(
                _maxQueueCount,
                state.Queue.Entries.Count);
            _maxQueueRevision = Math.Max(
                _maxQueueRevision,
                state.QueueRevision);
            _everNonEmpty |= state.Queue.Entries.Count > 0;
            WriteRecord(state, kind);
        }
        catch
        {
            // Keep metering observational and non-blocking to the caller.
        }
    }

    private void WriteRecord(
        AudioSessionState state,
        string kind)
    {
        AudioQueueEntry? current =
            state.Queue.CurrentEntryId is Guid currentId
                ? state.Queue.Entries.FirstOrDefault(
                    entry => entry.EntryId == currentId)
                : null;
        AudioSavedProgress? progress = null;
        if (current is not null)
        {
            state.Queue.Progress.TryGetValue(
                current.EntryId,
                out progress);
        }

        lock (SinkSync)
        {
            if (_sink is null)
            {
                return;
            }

            _sequence++;
            using var buffer = new MemoryStream(capacity: 1024);
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                writer.WriteString("schema", Schema);
                writer.WriteNumber("sequence", _sequence);
                writer.WriteString("kind", kind);
                writer.WriteString(
                    "recordedAtUtc",
                    DateTimeOffset.UtcNow.ToString(
                        "O",
                        CultureInfo.InvariantCulture));
                writer.WriteNumber("pid", ProcessId);
                writer.WriteString("session", _sessionToken);
                writer.WriteString(
                    "state",
                    state.State.ToString());
                writer.WriteBoolean(
                    "isClosing",
                    state.IsClosing);
                writer.WriteBoolean(
                    "isClosed",
                    state.IsClosed);
                writer.WriteNumber(
                    "queueRevision",
                    state.QueueRevision);
                writer.WriteNumber(
                    "queueCount",
                    state.Queue.Entries.Count);
                writer.WriteString(
                    "queueDigest",
                    ComputeQueueDigest(state.Queue.Entries));
                writer.WriteBoolean(
                    "everNonEmpty",
                    _everNonEmpty);
                writer.WriteNumber(
                    "maxQueueCount",
                    _maxQueueCount);
                writer.WriteNumber(
                    "maxQueueRevision",
                    _maxQueueRevision);
                WriteNullableGuid(
                    writer,
                    "currentEntryId",
                    current?.EntryId);
                WriteNullableGuid(
                    writer,
                    "currentAssetId",
                    current?.Asset.AssetId);
                WriteNullableInt64(
                    writer,
                    "currentMetadataVersion",
                    current?.Asset.ExpectedMetadataVersion);
                writer.WriteBoolean(
                    "positionKnown",
                    state.Position is not null);
                WriteNullableInt64(
                    writer,
                    "positionTicks",
                    state.Position?.Ticks);
                writer.WriteBoolean(
                    "durationKnown",
                    state.Duration is not null);
                WriteNullableInt64(
                    writer,
                    "durationTicks",
                    state.Duration?.Ticks);
                WriteNullableGuid(
                    writer,
                    "progressSourceAssetId",
                    progress?.Source.AssetId);
                WriteNullableInt64(
                    writer,
                    "progressSourceMetadataVersion",
                    progress?.Source.MetadataVersion);
                WriteNullableInt64(
                    writer,
                    "progressPositionTicks",
                    progress?.Position.Ticks);
                WriteNullableInt64(
                    writer,
                    "progressDurationTicks",
                    progress?.Duration?.Ticks);
                WriteNullableBoolean(
                    writer,
                    "progressCompleted",
                    progress?.Completed);
                writer.WriteNumber(
                    "volume",
                    state.Volume);
                writer.WriteBoolean(
                    "isMuted",
                    state.IsMuted);
                WriteNullableDouble(
                    writer,
                    "playbackRate",
                    state.PlaybackRate);
                writer.WriteNumber(
                    "prepareRequests",
                    _prepareRequests);
                writer.WriteNumber(
                    "playCoreRequests",
                    _playCoreRequests);
                writer.WriteNumber(
                    "adapterPlayRequests",
                    _adapterPlayRequests);
                writer.WriteNumber(
                    "adapterPlayReturns",
                    _adapterPlayReturns);
                writer.WriteNumber(
                    "stopRequests",
                    _stopRequests);
                writer.WriteEndObject();
            }

            byte[] line = buffer.ToArray();
            _sink.Write(line, 0, line.Length);
            _sink.WriteByte((byte)'\n');
            _sink.Flush();
        }
    }

    private static string ComputeQueueDigest(
        IReadOnlyList<AudioQueueEntry> entries)
    {
        var identity = new StringBuilder();
        foreach (AudioQueueEntry entry in entries)
        {
            identity.Append(entry.EntryId.ToString("D").ToLowerInvariant());
            identity.Append(':');
            identity.Append(
                entry.Asset.AssetId.ToString("D").ToLowerInvariant());
            identity.Append(':');
            identity.Append(
                entry.Asset.ExpectedMetadataVersion.ToString(
                    CultureInfo.InvariantCulture));
            identity.Append('\n');
        }

        return Convert.ToHexString(
                SHA256.HashData(
                    Encoding.UTF8.GetBytes(identity.ToString())))
            .ToLowerInvariant();
    }

    private static void WriteNullableGuid(
        Utf8JsonWriter writer,
        string name,
        Guid? value)
    {
        if (value is Guid actual)
        {
            writer.WriteString(
                name,
                actual.ToString("D").ToLowerInvariant());
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static void WriteNullableInt64(
        Utf8JsonWriter writer,
        string name,
        long? value)
    {
        if (value is long actual)
        {
            writer.WriteNumber(name, actual);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static void WriteNullableBoolean(
        Utf8JsonWriter writer,
        string name,
        bool? value)
    {
        if (value is bool actual)
        {
            writer.WriteBoolean(name, actual);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static void WriteNullableDouble(
        Utf8JsonWriter writer,
        string name,
        double? value)
    {
        if (value is double actual && double.IsFinite(actual))
        {
            writer.WriteNumber(name, actual);
        }
        else
        {
            writer.WriteNull(name);
        }
    }
}
#endif
