using System.Runtime.ExceptionServices;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Desktop.Services;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;
using WinMediaPlaybackState = Windows.Media.Playback.MediaPlaybackState;

namespace TraceFold.Media.Desktop.Audio;

/// <summary>
/// Desktop adapter over the Windows MediaPlayer stack. Application owns the queue;
/// this type owns only the currently prepared source and the measured player facts.
/// </summary>
public sealed class WindowsMediaPlaybackAdapter
    : IAudioPlaybackAdapter,
      IAudioPlaybackVolumeAdapter,
      IAudioPlaybackRateAdapter
{
    private readonly IUiDispatcher _dispatcher;
    private readonly IWindowsMediaPlaybackRuntimeFactory _runtimeFactory;
    private readonly SemaphoreSlim _commands = new(1, 1);
    private readonly object _sync = new();
    private IWindowsMediaPlaybackRuntime? _runtime;
    private Guid _playbackId;
    private bool _stopping;
    private bool _disposed;
    private TaskCompletionSource<AudioPlaybackObservation?>? _seekCompletion;
    private IWindowsMediaPlaybackRuntime? _seekRuntime;
    private Guid _seekPlaybackId;
    private AudioPlaybackObservation? _playbackFailure;
    private double _desiredVolume = 1.0;
    private bool _desiredMuted;
    private long _volumeRequestVersion;
    private double _desiredPlaybackRate =
        AudioPlaybackRateOptions.Default;

    public WindowsMediaPlaybackAdapter(IUiDispatcher dispatcher)
        : this(dispatcher, new WindowsMediaPlaybackRuntimeFactory())
    {
    }

    internal WindowsMediaPlaybackAdapter(
        IUiDispatcher dispatcher,
        IWindowsMediaPlaybackRuntimeFactory runtimeFactory)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _runtimeFactory = runtimeFactory ?? throw new ArgumentNullException(nameof(runtimeFactory));
    }

    public event Action<AudioPlaybackObservation>? PlaybackChanged;

    public async Task<AudioPlaybackObservation> PrepareAsync(
        Guid playbackId,
        IAudioSourceLease source,
        TimeSpan? resumePosition,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (playbackId == Guid.Empty)
            throw new AudioException(AudioErrorCode.ContextMismatch);
        if (resumePosition < TimeSpan.Zero)
            throw new AudioException(AudioErrorCode.ProgressUnknown);

        await _commands.WaitAsync(cancellationToken);
        try
        {
            ThrowIfDisposed();
            lock (_sync)
            {
                if (_runtime is not null)
                    throw new AudioException(AudioErrorCode.PlaybackFailed);
            }

            var opened = new TaskCompletionSource<AudioPlaybackObservation?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            IWindowsMediaPlaybackRuntime? openingRuntime = null;
            await InvokeOnDispatcherAsync(async cancellation =>
            {
                cancellation.ThrowIfCancellationRequested();
                IWindowsMediaPlaybackRuntime runtime = _runtimeFactory.Create();
                Attach(runtime, playbackId, opened);
                double desiredVolume;
                bool desiredMuted;
                lock (_sync)
                {
                    _runtime = runtime;
                    _playbackId = playbackId;
                    _stopping = false;
                    _playbackFailure = null;
                    desiredVolume = _desiredVolume;
                    desiredMuted = _desiredMuted;
                }
                ApplyVolumeAndReadBack(
                    runtime,
                    desiredVolume,
                    desiredMuted);

                openingRuntime = runtime;
                runtime.SetSource(source.Content, source.ContentType);
                await Task.CompletedTask;
            }, cancellationToken);

            AudioPlaybackObservation? openingFailure =
                await opened.Task.WaitAsync(cancellationToken);

            IWindowsMediaPlaybackRuntime runtime = openingRuntime
                ?? throw new AudioException(AudioErrorCode.ContextMismatch);
            if (openingFailure is not null)
                return openingFailure with { PlaybackId = playbackId };

            await InvokeOnDispatcherAsync(async _ =>
            {
                double desiredPlaybackRate;
                lock (_sync)
                    desiredPlaybackRate = _desiredPlaybackRate;
                TryEnsurePlaybackRateAndReadBack(
                    runtime,
                    desiredPlaybackRate);
                await Task.CompletedTask;
            }, cancellationToken);

            if (resumePosition is TimeSpan resume && resume > TimeSpan.Zero)
            {
                AudioPlaybackObservation? seekFailure = await SeekCoreAsync(
                    runtime, playbackId, resume, cancellationToken);
                if (seekFailure is not null)
                    return seekFailure;
            }

            AudioPlaybackObservation prepared = await SnapshotOnDispatcherAsync(
                runtime, playbackId, cancellationToken);
            return prepared.State == AudioPlaybackState.Unknown
                ? prepared with { State = AudioPlaybackState.Paused }
                : prepared;
        }
        finally
        {
            _commands.Release();
        }
    }

    public Task<AudioPlaybackObservation> PlayAsync(
        Guid playbackId,
        CancellationToken cancellationToken) =>
        ExecuteRuntimeCommandAsync(
            playbackId,
            runtime => runtime.Play(),
            cancellationToken,
            applyPlaybackSettingsBeforeCommand: true);

    public Task<AudioPlaybackObservation> PauseAsync(
        Guid playbackId,
        CancellationToken cancellationToken) =>
        ExecuteRuntimeCommandAsync(
            playbackId,
            runtime => runtime.Pause(),
            cancellationToken);

    public async Task<AudioPlaybackObservation> SeekAsync(
        Guid playbackId,
        TimeSpan position,
        CancellationToken cancellationToken)
    {
        if (position < TimeSpan.Zero)
            throw new AudioException(AudioErrorCode.ProgressUnknown);

        await _commands.WaitAsync(cancellationToken);
        try
        {
            IWindowsMediaPlaybackRuntime runtime = GetCurrent(playbackId);
            AudioPlaybackObservation? failure;
            lock (_sync) failure = _playbackFailure;
            if (failure is not null)
                return failure;

            failure = await SeekCoreAsync(
                runtime, playbackId, position, cancellationToken);
            if (failure is not null)
                return failure;
            return await SnapshotOnDispatcherAsync(runtime, playbackId, cancellationToken);
        }
        finally
        {
            _commands.Release();
        }
    }

    public async Task<AudioPlaybackSettings> SetVolumeAsync(
        double volume,
        bool isMuted,
        CancellationToken cancellationToken)
    {
        if (!double.IsFinite(volume) || volume < 0 || volume > 1)
            throw new AudioException(AudioErrorCode.StateInvalid);

        await _commands.WaitAsync(cancellationToken);
        try
        {
            ThrowIfDisposed();
            double previousVolume;
            bool previousMuted;
            long requestVersion;
            IWindowsMediaPlaybackRuntime? runtime;
            lock (_sync)
            {
                previousVolume = _desiredVolume;
                previousMuted = _desiredMuted;
                requestVersion = ++_volumeRequestVersion;
                _desiredVolume = volume;
                _desiredMuted = isMuted;
                runtime = _runtime;
            }

            if (runtime is null)
                return new AudioPlaybackSettings(volume, isMuted);

            try
            {
                MediaRuntimeSnapshot snapshot = default;
                await InvokeOnDispatcherAsync(async cancellation =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    snapshot = ApplyVolumeAndReadBack(
                        runtime,
                        volume,
                        isMuted);
                    await Task.CompletedTask;
                }, cancellationToken);
                return new AudioPlaybackSettings(
                    snapshot.Volume,
                    snapshot.IsMuted);
            }
            catch (Exception failure)
            {
                bool safeMuted = previousMuted || isMuted;
                AudioPlaybackSettings? safeSettings = null;
                try
                {
                    MediaRuntimeSnapshot recovered = default;
                    await InvokeOnDispatcherAsync(async cancellation =>
                    {
                        cancellation.ThrowIfCancellationRequested();
                        recovered = ApplyVolumeAndReadBack(
                            runtime,
                            previousVolume,
                            safeMuted);
                        await Task.CompletedTask;
                    }, CancellationToken.None);
                    if (VolumeMatches(
                            recovered,
                            previousVolume,
                            safeMuted))
                    {
                        safeSettings = new AudioPlaybackSettings(
                            recovered.Volume,
                            recovered.IsMuted);
                    }
                }
                catch
                {
                    // Actual runtime state is unknown. Keep future runtimes muted.
                }

                lock (_sync)
                {
                    if (_volumeRequestVersion == requestVersion)
                    {
                        _desiredVolume = safeSettings?.Volume
                            ?? previousVolume;
                        _desiredMuted = safeSettings?.IsMuted ?? true;
                    }
                }
                if (safeSettings is { } applied)
                {
                    failure.Data["audio.volume.safe_settings"] = applied;
                }
                else
                {
                    failure.Data["audio.volume.safety_unknown"] = true;
                }
                ExceptionDispatchInfo.Capture(failure).Throw();
                throw;
            }
        }
        finally
        {
            _commands.Release();
        }
    }

    public async Task<AudioPlaybackRateSettings> SetPlaybackRateAsync(
        Guid playbackId,
        double rate,
        CancellationToken cancellationToken)
    {
        if (!AudioPlaybackRateOptions.IsSupported(rate))
            throw new AudioException(AudioErrorCode.StateInvalid);

        await _commands.WaitAsync(cancellationToken);
        try
        {
            ThrowIfDisposed();
            IWindowsMediaPlaybackRuntime runtime =
                GetCurrent(playbackId);
            AudioPlaybackObservation? playbackFailure;
            double previousRate;
            lock (_sync)
            {
                playbackFailure = _playbackFailure;
                previousRate = _desiredPlaybackRate;
            }
            if (playbackFailure is not null)
            {
                throw new AudioException(
                    playbackFailure.ErrorCode
                        ?? AudioErrorCode.PlaybackFailed);
            }

            try
            {
                MediaRuntimeSnapshot applied = default;
                await InvokeOnDispatcherAsync(async cancellation =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    applied = ApplyPlaybackRateAndReadBack(
                        runtime,
                        rate);
                    await Task.CompletedTask;
                }, cancellationToken);
                lock (_sync)
                {
                    _desiredPlaybackRate =
                        applied.PlaybackRate is double actualRate
                        && AudioPlaybackRateOptions.IsSupported(
                            actualRate)
                            ? actualRate
                            : AudioPlaybackRateOptions.Default;
                }
                return new AudioPlaybackRateSettings(
                    applied.PlaybackRate!.Value);
            }
            catch (Exception failure)
            {
                AudioPlaybackRateSettings? safeSettings =
                    await RecoverPlaybackRateAsync(
                        runtime,
                        previousRate);
                lock (_sync)
                {
                    _desiredPlaybackRate =
                        safeSettings is { } safeForDesired
                        && AudioPlaybackRateOptions.IsSupported(
                            safeForDesired.Rate)
                            ? safeForDesired.Rate
                            : previousRate;
                }
                if (safeSettings is { } safeToAttach)
                {
                    failure.Data[
                        "audio.playback_rate.safe_settings"] =
                        safeToAttach;
                }
                else
                {
                    failure.Data[
                        "audio.playback_rate.safety_unknown"] =
                        true;
                }
                ExceptionDispatchInfo.Capture(failure).Throw();
                throw;
            }
        }
        finally
        {
            _commands.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _commands.WaitAsync(cancellationToken);
        try
        {
            IWindowsMediaPlaybackRuntime? runtime;
            lock (_sync)
            {
                runtime = _runtime;
                if (runtime is null)
                    return;
                _stopping = true;
                _playbackId = Guid.Empty;
                _seekCompletion?.TrySetCanceled(CancellationToken.None);
                _seekCompletion = null;
                _seekRuntime = null;
                _seekPlaybackId = Guid.Empty;
            }

            await InvokeOnDispatcherAsync(async cancellation =>
            {
                cancellation.ThrowIfCancellationRequested();
                runtime.Close();
                await Task.CompletedTask;
            }, cancellationToken);

            lock (_sync)
            {
                if (!ReferenceEquals(_runtime, runtime))
                    return;
                _runtime = null;
                _stopping = false;
                _playbackFailure = null;
            }
        }
        finally
        {
            _commands.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        await StopAsync(CancellationToken.None);
        _disposed = true;
        _commands.Dispose();
    }

    private async Task<AudioPlaybackObservation> ExecuteRuntimeCommandAsync(
        Guid playbackId,
        Action<IWindowsMediaPlaybackRuntime> command,
        CancellationToken cancellationToken,
        bool applyPlaybackSettingsBeforeCommand = false)
    {
        ArgumentNullException.ThrowIfNull(command);
        await _commands.WaitAsync(cancellationToken);
        try
        {
            IWindowsMediaPlaybackRuntime runtime = GetCurrent(playbackId);
            lock (_sync)
            {
                if (_playbackFailure is AudioPlaybackObservation failure)
                    return failure;
            }
            await InvokeOnDispatcherAsync(async cancellation =>
            {
                cancellation.ThrowIfCancellationRequested();
                double? desiredPlaybackRate = null;
                if (applyPlaybackSettingsBeforeCommand)
                {
                    double desiredVolume;
                    bool desiredMuted;
                    lock (_sync)
                    {
                        desiredVolume = _desiredVolume;
                        desiredMuted = _desiredMuted;
                        desiredPlaybackRate =
                            _desiredPlaybackRate;
                    }
                    ApplyVolumeAndReadBack(
                        runtime,
                        desiredVolume,
                        desiredMuted);
                    if (desiredPlaybackRate is double rate)
                    {
                        TryEnsurePlaybackRateAndReadBack(
                            runtime,
                            rate);
                    }
                }
                command(runtime);
                if (applyPlaybackSettingsBeforeCommand
                    && desiredPlaybackRate is double playRate)
                {
                    TryEnsurePlaybackRateAndReadBack(
                        runtime,
                        playRate);
                }
                await Task.CompletedTask;
            }, cancellationToken);
            return await SnapshotOnDispatcherAsync(runtime, playbackId, cancellationToken);
        }
        finally
        {
            _commands.Release();
        }
    }

    private static MediaRuntimeSnapshot ApplyVolumeAndReadBack(
        IWindowsMediaPlaybackRuntime runtime,
        double volume,
        bool isMuted)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        MediaRuntimeSnapshot current = runtime.Snapshot();
        if (!current.IsMuted && isMuted)
        {
            // Mute at the current level before writing the requested level.
            runtime.SetVolume(current.Volume, true);
        }
        else if (current.IsMuted && !isMuted)
        {
            // Apply the requested level while still muted, then unmute once.
            runtime.SetVolume(volume, true);
        }

        runtime.SetVolume(volume, isMuted);
        MediaRuntimeSnapshot applied = runtime.Snapshot();
        if (!VolumeMatches(applied, volume, isMuted))
            throw new AudioException(AudioErrorCode.PlaybackFailed);
        return applied;
    }

    private static MediaRuntimeSnapshot
        ApplyPlaybackRateAndReadBack(
            IWindowsMediaPlaybackRuntime runtime,
            double rate)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        if (!AudioPlaybackRateOptions.IsSupported(rate))
            throw new AudioException(AudioErrorCode.StateInvalid);
        runtime.SetPlaybackRate(rate);
        MediaRuntimeSnapshot applied = runtime.Snapshot();
        if (!PlaybackRateMatches(applied, rate))
            throw new AudioException(AudioErrorCode.PlaybackFailed);
        return applied;
    }

    private static MediaRuntimeSnapshot
        EnsurePlaybackRateAndReadBack(
            IWindowsMediaPlaybackRuntime runtime,
            double rate)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        MediaRuntimeSnapshot current = runtime.Snapshot();
        return PlaybackRateMatches(current, rate)
            ? current
            : ApplyPlaybackRateAndReadBack(runtime, rate);
    }

    private static void TryEnsurePlaybackRateAndReadBack(
        IWindowsMediaPlaybackRuntime runtime,
        double rate)
    {
        try
        {
            _ = EnsurePlaybackRateAndReadBack(runtime, rate);
        }
        catch
        {
            // Rate is optional runtime capability. It must not prevent an
            // otherwise playable source from opening, playing or auto-advancing.
        }
    }

    private async Task<AudioPlaybackRateSettings?>
        RecoverPlaybackRateAsync(
            IWindowsMediaPlaybackRuntime runtime,
            double previousRate)
    {
        try
        {
            MediaRuntimeSnapshot recovered = default;
            await InvokeOnDispatcherAsync(async cancellation =>
            {
                cancellation.ThrowIfCancellationRequested();
                recovered = ApplyPlaybackRateAndReadBack(
                    runtime,
                    previousRate);
                await Task.CompletedTask;
            }, CancellationToken.None);
            return PlaybackRateMatches(recovered, previousRate)
                ? new AudioPlaybackRateSettings(
                    recovered.PlaybackRate!.Value)
                : null;
        }
        catch
        {
            try
            {
                MediaRuntimeSnapshot observed = default;
                await InvokeOnDispatcherAsync(async _ =>
                {
                    observed = runtime.Snapshot();
                    await Task.CompletedTask;
                }, CancellationToken.None);
                return IsValidObservedPlaybackRate(
                    observed.PlaybackRate)
                        ? new AudioPlaybackRateSettings(
                            observed.PlaybackRate!.Value)
                        : null;
            }
            catch
            {
                return null;
            }
        }
    }

    private static bool VolumeMatches(
        MediaRuntimeSnapshot snapshot,
        double volume,
        bool isMuted) =>
        double.IsFinite(snapshot.Volume)
        && Math.Abs(snapshot.Volume - volume) <= 0.001
        && snapshot.IsMuted == isMuted;

    private static bool PlaybackRateMatches(
        MediaRuntimeSnapshot snapshot,
        double rate) =>
        snapshot.PlaybackRate is double observed
        && IsValidObservedPlaybackRate(observed)
        && Math.Abs(observed - rate) <= 0.0001;

    private static bool IsValidObservedPlaybackRate(
        double? rate) =>
        rate is double value
        && double.IsFinite(value)
        && value > 0;

    private async Task<AudioPlaybackObservation?> SeekCoreAsync(
        IWindowsMediaPlaybackRuntime runtime,
        Guid playbackId,
        TimeSpan position,
        CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<AudioPlaybackObservation?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync)
        {
            EnsureCurrentLocked(runtime, playbackId);
            _seekCompletion = completion;
            _seekRuntime = runtime;
            _seekPlaybackId = playbackId;
        }

        try
        {
            await InvokeOnDispatcherAsync(async cancellation =>
            {
                cancellation.ThrowIfCancellationRequested();
                MediaRuntimeSnapshot snapshot = runtime.Snapshot();
                if (snapshot.Duration > TimeSpan.Zero && position > snapshot.Duration)
                    throw new AudioException(AudioErrorCode.ProgressUnknown);
                runtime.Seek(position);
                await Task.CompletedTask;
            }, cancellationToken);

            return await completion.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_seekCompletion, completion))
                {
                    _seekCompletion = null;
                    _seekRuntime = null;
                    _seekPlaybackId = Guid.Empty;
                }
            }
        }
    }

    private void Attach(
        IWindowsMediaPlaybackRuntime runtime,
        Guid playbackId,
        TaskCompletionSource<AudioPlaybackObservation?> opened)
    {
        runtime.Opened += () => opened.TrySetResult(null);
        runtime.Failed += failure =>
        {
            AudioPlaybackObservation observation = FailureObservation(playbackId, failure);
            opened.TrySetResult(observation);
            TaskCompletionSource<AudioPlaybackObservation?>? seekCompletion;
            lock (_sync)
            {
                bool current = !_disposed && !_stopping
                    && ReferenceEquals(_runtime, runtime)
                    && _playbackId == playbackId;
                if (current)
                    _playbackFailure = observation;
                seekCompletion = current
                    && ReferenceEquals(_seekRuntime, runtime)
                    && _seekPlaybackId == playbackId
                    ? _seekCompletion
                    : null;
            }
            seekCompletion?.TrySetResult(observation);
            _ = InvokeDispatchedObservationAsync(runtime, playbackId, observation);
        };
        runtime.PlaybackStateChanged += () => PublishSnapshot(runtime, playbackId);
        runtime.PositionChanged += () => PublishSnapshot(runtime, playbackId);
        runtime.NaturalDurationChanged += () => PublishSnapshot(runtime, playbackId);
        runtime.PlaybackRateChanged += () =>
            PublishPlaybackRateSnapshot(runtime, playbackId);
        runtime.PlaybackEnded += () => PublishSnapshot(runtime, playbackId);
        runtime.SeekCompleted += () =>
        {
            TaskCompletionSource<AudioPlaybackObservation?>? completion;
            lock (_sync)
            {
                completion = !_disposed && !_stopping
                    && ReferenceEquals(_runtime, runtime)
                    && ReferenceEquals(_seekRuntime, runtime)
                    && _playbackId == playbackId
                    && _seekPlaybackId == playbackId
                    ? _seekCompletion
                    : null;
            }
            completion?.TrySetResult(null);
        };
    }

    private void PublishSnapshot(
        IWindowsMediaPlaybackRuntime runtime,
        Guid playbackId)
    {
        if (!IsCurrent(runtime, playbackId))
            return;

        _ = InvokeDispatchedPublishAsync(runtime, playbackId);
    }

    private void PublishPlaybackRateSnapshot(
        IWindowsMediaPlaybackRuntime runtime,
        Guid playbackId)
    {
        if (!IsCurrent(runtime, playbackId))
            return;

        _ = InvokeDispatchedPlaybackRatePublishAsync(
            runtime,
            playbackId);
    }

    private async Task InvokeDispatchedPublishAsync(
        IWindowsMediaPlaybackRuntime runtime,
        Guid playbackId)
    {
        try
        {
            await InvokeOnDispatcherAsync(async _ =>
            {
                if (IsCurrent(runtime, playbackId))
                {
                    AudioPlaybackObservation? failure;
                    lock (_sync) failure = _playbackFailure;
                    AudioPlaybackObservation observation = failure ?? ToObservation(
                        playbackId, runtime.Snapshot(), failure: null);
                    lock (_sync) observation = _playbackFailure ?? observation;
                    Publish(runtime, playbackId, observation);
                }
                await Task.CompletedTask;
            }, CancellationToken.None);
        }
        catch (Exception)
        {
            // A closing or rejected UI dispatcher owns the failure. Application
            // close reports ReleaseUnknown if the player cannot be stopped.
        }
    }

    private async Task InvokeDispatchedObservationAsync(
        IWindowsMediaPlaybackRuntime runtime,
        Guid playbackId,
        AudioPlaybackObservation observation)
    {
        try
        {
            await InvokeOnDispatcherAsync(async _ =>
            {
                Publish(runtime, playbackId, observation);
                await Task.CompletedTask;
            }, CancellationToken.None);
        }
        catch (Exception)
        {
            // A closing or rejected UI dispatcher owns the failure. Application
            // close reports ReleaseUnknown if the player cannot be stopped.
        }
    }

    private async Task InvokeDispatchedPlaybackRatePublishAsync(
        IWindowsMediaPlaybackRuntime runtime,
        Guid playbackId)
    {
        try
        {
            await InvokeOnDispatcherAsync(async _ =>
            {
                if (IsCurrent(runtime, playbackId))
                {
                    lock (_sync)
                    {
                        if (_playbackFailure is not null)
                            return;
                    }
                    AudioPlaybackObservation observation =
                        ToObservation(
                            playbackId,
                            runtime.Snapshot(),
                            failure: null) with
                        {
                            Kind =
                                AudioPlaybackObservationKind
                                    .PlaybackRateOnly
                        };
                    Publish(runtime, playbackId, observation);
                }
                await Task.CompletedTask;
            }, CancellationToken.None);
        }
        catch
        {
            // Rate-only presentation cannot break playback or close ownership.
        }
    }

    private static AudioPlaybackObservation FailureObservation(
        Guid playbackId,
        MediaRuntimeFailure failure) =>
        new(
            playbackId,
            failure.Kind switch
            {
                MediaRuntimeFailureKind.Decoding => AudioPlaybackState.CodecUnknown,
                MediaRuntimeFailureKind.SourceNotSupported => AudioPlaybackState.Unsupported,
                _ => AudioPlaybackState.Failed
            },
            failure.Position,
            failure.Duration,
            AudioErrorCode.PlaybackFailed);

    private static AudioPlaybackObservation ToObservation(
        Guid playbackId,
        MediaRuntimeSnapshot snapshot,
        MediaRuntimeFailure? failure) =>
        failure is MediaRuntimeFailure knownFailure
            ? FailureObservation(playbackId, knownFailure)
            : new(
                playbackId,
                snapshot.State switch
                {
                    MediaRuntimePlaybackState.Buffering => AudioPlaybackState.Buffering,
                    MediaRuntimePlaybackState.Playing => AudioPlaybackState.Playing,
                    MediaRuntimePlaybackState.Paused => AudioPlaybackState.Paused,
                    MediaRuntimePlaybackState.Ended => AudioPlaybackState.Ended,
                    MediaRuntimePlaybackState.None => AudioPlaybackState.Unknown,
                    MediaRuntimePlaybackState.Opening => AudioPlaybackState.Unknown,
                    _ => AudioPlaybackState.Unknown
                },
                snapshot.Position >= TimeSpan.Zero ? snapshot.Position : null,
                snapshot.Duration > TimeSpan.Zero ? snapshot.Duration : null,
                PlaybackRate: IsValidObservedPlaybackRate(
                    snapshot.PlaybackRate)
                        ? snapshot.PlaybackRate
                        : null);

    private void Publish(
        IWindowsMediaPlaybackRuntime runtime,
        Guid playbackId,
        AudioPlaybackObservation observation)
    {
        if (!IsCurrent(runtime, playbackId))
            return;

        try
        {
            PlaybackChanged?.Invoke(observation);
        }
        catch (Exception)
        {
            // MediaPlayer event dispatch must not be faulted by a consumer callback.
        }
    }

    private async Task<AudioPlaybackObservation> SnapshotOnDispatcherAsync(
        IWindowsMediaPlaybackRuntime runtime,
        Guid playbackId,
        CancellationToken cancellationToken)
    {
        AudioPlaybackObservation? observation = null;
        await InvokeOnDispatcherAsync(async cancellation =>
        {
            cancellation.ThrowIfCancellationRequested();
            EnsureCurrent(runtime, playbackId);
            AudioPlaybackObservation candidate;
            lock (_sync) observation = _playbackFailure;
            candidate = observation ?? ToObservation(
                playbackId, runtime.Snapshot(), failure: null);
            lock (_sync) observation = _playbackFailure ?? candidate;
            await Task.CompletedTask;
        }, cancellationToken);
        return observation ?? throw new AudioException(AudioErrorCode.PlaybackFailed);
    }

    private IWindowsMediaPlaybackRuntime GetCurrent(Guid playbackId)
    {
        ThrowIfDisposed();
        lock (_sync)
        {
            IWindowsMediaPlaybackRuntime runtime = _runtime
                ?? throw new AudioException(AudioErrorCode.ContextMismatch);
            EnsureCurrentLocked(runtime, playbackId);
            return runtime;
        }
    }

    private void EnsureCurrent(
        IWindowsMediaPlaybackRuntime runtime,
        Guid playbackId)
    {
        lock (_sync) EnsureCurrentLocked(runtime, playbackId);
    }

    private void EnsureCurrentLocked(
        IWindowsMediaPlaybackRuntime runtime,
        Guid playbackId)
    {
        if (_disposed || _stopping || !ReferenceEquals(_runtime, runtime)
            || playbackId == Guid.Empty || _playbackId != playbackId)
            throw new AudioException(AudioErrorCode.ContextMismatch);
    }

    private bool IsCurrent(
        IWindowsMediaPlaybackRuntime runtime,
        Guid playbackId)
    {
        lock (_sync)
            return !_disposed && !_stopping
                && ReferenceEquals(_runtime, runtime)
                && playbackId != Guid.Empty
                && _playbackId == playbackId;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new AudioException(AudioErrorCode.Closed);
    }

    private async Task InvokeOnDispatcherAsync(
        Func<CancellationToken, Task> callback,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatcher.Enqueue(() =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                completion.TrySetCanceled(cancellationToken);
                return;
            }

            _ = RunAsync();
        });

        await completion.Task;

        async Task RunAsync()
        {
            try
            {
                await callback(cancellationToken);
                completion.TrySetResult();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                completion.TrySetCanceled(cancellationToken);
            }
            catch (Exception error)
            {
                completion.TrySetException(error);
            }
        }
    }
}

internal interface IWindowsMediaPlaybackRuntimeFactory
{
    IWindowsMediaPlaybackRuntime Create();
}

internal interface IWindowsMediaPlaybackRuntime
{
    event Action? Opened;
    event Action<MediaRuntimeFailure>? Failed;
    event Action? PlaybackStateChanged;
    event Action? PositionChanged;
    event Action? NaturalDurationChanged;
    event Action? PlaybackRateChanged;
    event Action? PlaybackEnded;
    event Action? SeekCompleted;

    void SetSource(Stream content, string? contentType);
    void Play();
    void Pause();
    void Seek(TimeSpan position);
    void SetVolume(double volume, bool isMuted);
    void SetPlaybackRate(double rate);
    MediaRuntimeSnapshot Snapshot();
    void Close();
}

internal enum MediaRuntimePlaybackState
{
    None,
    Opening,
    Buffering,
    Playing,
    Paused,
    Ended
}

internal readonly record struct MediaRuntimeSnapshot(
    MediaRuntimePlaybackState State,
    TimeSpan Position,
    TimeSpan Duration,
    double Volume = 1.0,
    bool IsMuted = false,
    double? PlaybackRate = AudioPlaybackRateOptions.Default);

internal enum MediaRuntimeFailureKind
{
    Unknown,
    Aborted,
    Network,
    Decoding,
    SourceNotSupported
}

internal readonly record struct MediaRuntimeFailure(
    MediaRuntimeFailureKind Kind,
    TimeSpan? Position = null,
    TimeSpan? Duration = null);

internal sealed class WindowsMediaPlaybackRuntimeFactory
    : IWindowsMediaPlaybackRuntimeFactory
{
    public IWindowsMediaPlaybackRuntime Create() =>
        new WindowsMediaPlaybackRuntime();
}

internal sealed class WindowsMediaPlaybackRuntime : IWindowsMediaPlaybackRuntime
{
    private readonly MediaPlayer _player;
    private readonly MediaPlaybackSession _playbackSession;
    private readonly OneShotReleasePlan _releasePlan;
    private MediaSource? _source;
    private NonClosingStream? _stream;
    private IRandomAccessStream? _randomAccessStream;
    private bool _closed;
    private bool _ended;
    private bool _opened;
    private bool _eventsDetached;
    private bool _sourceDetached;
    private bool _playerDisposed;
    private bool _mediaSourceDisposed;
    private bool _randomAccessDisposed;
    private bool _streamDisposed;

    public WindowsMediaPlaybackRuntime()
    {
        _player = new MediaPlayer
        {
            AutoPlay = false
        };
        _player.CommandManager.IsEnabled = false;
        _playbackSession = _player.PlaybackSession;
        _player.MediaOpened += OnMediaOpened;
        _player.MediaFailed += OnMediaFailed;
        _player.MediaEnded += OnMediaEnded;
        _playbackSession.PlaybackStateChanged += OnPlaybackStateChanged;
        _playbackSession.PositionChanged += OnPositionChanged;
        _playbackSession.NaturalDurationChanged += OnNaturalDurationChanged;
        _playbackSession.PlaybackRateChanged += OnPlaybackRateChanged;
        _playbackSession.SeekCompleted += OnSeekCompleted;
        _releasePlan = new OneShotReleasePlan(
            ("detach-events", null, DetachEvents),
            ("source-detach", null, DetachSource),
            ("player-dispose", null, DisposePlayer),
            ("media-source-dispose", "player-dispose", DisposeMediaSource),
            ("random-access-dispose", "media-source-dispose", DisposeRandomAccessStream),
            ("borrowed-stream-dispose", "random-access-dispose", DisposeBorrowedStream));
    }

    public event Action? Opened;
    public event Action<MediaRuntimeFailure>? Failed;
    public event Action? PlaybackStateChanged;
    public event Action? PositionChanged;
    public event Action? NaturalDurationChanged;
    public event Action? PlaybackRateChanged;
    public event Action? PlaybackEnded;
    public event Action? SeekCompleted;

    public void SetSource(Stream content, string? contentType)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        ArgumentNullException.ThrowIfNull(content);
        if (_source is not null)
            throw new InvalidOperationException("A Windows media source is already owned.");
        if (!content.CanRead || !content.CanSeek || content.CanWrite)
            throw new AudioException(AudioErrorCode.SourceUnavailable);

        content.Position = 0;
        _stream = new NonClosingStream(content);
        _randomAccessStream = _stream.AsRandomAccessStream();
        _source = MediaSource.CreateFromStream(
            _randomAccessStream,
            string.IsNullOrWhiteSpace(contentType)
                ? "application/octet-stream"
                : contentType);
        _player.Source = _source;
    }

    public void Play()
    {
        ThrowIfClosed();
        _ended = false;
        _player.Play();
    }

    public void Pause()
    {
        ThrowIfClosed();
        _player.Pause();
    }

    public void Seek(TimeSpan position)
    {
        ThrowIfClosed();
        if (position < TimeSpan.Zero)
            throw new AudioException(AudioErrorCode.ProgressUnknown);
        _ended = false;
        _playbackSession.Position = position;
    }

    public void SetVolume(double volume, bool isMuted)
    {
        ThrowIfClosed();
        if (!double.IsFinite(volume) || volume < 0 || volume > 1)
            throw new AudioException(AudioErrorCode.StateInvalid);
        _player.Volume = volume;
        _player.IsMuted = isMuted;
    }

    public void SetPlaybackRate(double rate)
    {
        ThrowIfClosed();
        if (!AudioPlaybackRateOptions.IsSupported(rate))
            throw new AudioException(AudioErrorCode.StateInvalid);
        _playbackSession.PlaybackRate = rate;
    }

    public MediaRuntimeSnapshot Snapshot()
    {
        ThrowIfClosed();
        WinMediaPlaybackState state = _playbackSession.PlaybackState;
        double? playbackRate = null;
        try
        {
            double observed = _playbackSession.PlaybackRate;
            if (double.IsFinite(observed) && observed > 0)
                playbackRate = observed;
        }
        catch
        {
            // Playback remains usable when this optional readback is unavailable.
        }
        return new(
            _ended
                ? MediaRuntimePlaybackState.Ended
                : state switch
                {
                    WinMediaPlaybackState.None => _opened
                        ? MediaRuntimePlaybackState.Paused
                        : MediaRuntimePlaybackState.None,
                    WinMediaPlaybackState.Opening => MediaRuntimePlaybackState.Opening,
                    WinMediaPlaybackState.Buffering => MediaRuntimePlaybackState.Buffering,
                    WinMediaPlaybackState.Playing => MediaRuntimePlaybackState.Playing,
                    WinMediaPlaybackState.Paused => MediaRuntimePlaybackState.Paused,
                    _ => MediaRuntimePlaybackState.None
                },
            _playbackSession.Position,
            _playbackSession.NaturalDuration,
            _player.Volume,
            _player.IsMuted,
            playbackRate);
    }

    public void Close()
    {
        if (_closed)
            return;

        _releasePlan.Release();
        ClearReleasedReferences();
        _closed = true;
    }

    private void DetachEvents()
    {
        if (_eventsDetached)
            return;
        _player.MediaOpened -= OnMediaOpened;
        _player.MediaFailed -= OnMediaFailed;
        _player.MediaEnded -= OnMediaEnded;
        _playbackSession.PlaybackStateChanged -= OnPlaybackStateChanged;
        _playbackSession.PositionChanged -= OnPositionChanged;
        _playbackSession.NaturalDurationChanged -= OnNaturalDurationChanged;
        _playbackSession.PlaybackRateChanged -= OnPlaybackRateChanged;
        _playbackSession.SeekCompleted -= OnSeekCompleted;
        _eventsDetached = true;
    }

    private void DetachSource()
    {
        if (_sourceDetached)
            return;
        if (_playerDisposed)
        {
            _sourceDetached = true;
            return;
        }
        _player.Source = null;
        _sourceDetached = true;
    }

    private void DisposePlayer()
    {
        if (_playerDisposed)
            return;
        _player.Dispose();
        _playerDisposed = true;
        _eventsDetached = true;
        _sourceDetached = true;
    }

    private void DisposeMediaSource()
    {
        if (_mediaSourceDisposed)
            return;
        _source?.Dispose();
        _mediaSourceDisposed = true;
    }

    private void DisposeRandomAccessStream()
    {
        if (_randomAccessDisposed)
            return;
        _randomAccessStream?.Dispose();
        _randomAccessDisposed = true;
    }

    private void DisposeBorrowedStream()
    {
        if (_streamDisposed)
            return;
        _stream?.Dispose();
        _streamDisposed = true;
    }

    private void ClearReleasedReferences()
    {
        _source = null;
        _randomAccessStream = null;
        _stream = null;
    }

    private void OnMediaOpened(MediaPlayer sender, object args)
    {
        _ = sender;
        _ = args;
        _opened = true;
        _ended = false;
        Opened?.Invoke();
    }

    private void OnMediaFailed(
        MediaPlayer sender,
        MediaPlayerFailedEventArgs args)
    {
        _ = sender;
        TimeSpan? position = null;
        TimeSpan? duration = null;
        try
        {
            TimeSpan measuredPosition = _playbackSession.Position;
            TimeSpan measuredDuration = _playbackSession.NaturalDuration;
            if (measuredPosition >= TimeSpan.Zero)
                position = measuredPosition;
            if (measuredDuration > TimeSpan.Zero)
                duration = measuredDuration;
        }
        catch (Exception)
        {
        }

        Failed?.Invoke(new(
            args.Error switch
            {
                MediaPlayerError.Aborted => MediaRuntimeFailureKind.Aborted,
                MediaPlayerError.NetworkError => MediaRuntimeFailureKind.Network,
                MediaPlayerError.DecodingError => MediaRuntimeFailureKind.Decoding,
                MediaPlayerError.SourceNotSupported => MediaRuntimeFailureKind.SourceNotSupported,
                _ => MediaRuntimeFailureKind.Unknown
            },
            position,
            duration));
    }

    private void OnMediaEnded(MediaPlayer sender, object args)
    {
        _ = sender;
        _ = args;
        _ended = true;
        PlaybackEnded?.Invoke();
    }

    private void OnPlaybackStateChanged(
        MediaPlaybackSession sender,
        object args)
    {
        _ = sender;
        _ = args;
        PlaybackStateChanged?.Invoke();
    }

    private void OnPositionChanged(
        MediaPlaybackSession sender,
        object args)
    {
        _ = sender;
        _ = args;
        PositionChanged?.Invoke();
    }

    private void OnNaturalDurationChanged(
        MediaPlaybackSession sender,
        object args)
    {
        _ = sender;
        _ = args;
        NaturalDurationChanged?.Invoke();
    }

    private void OnPlaybackRateChanged(
        MediaPlaybackSession sender,
        object args)
    {
        _ = sender;
        _ = args;
        PlaybackRateChanged?.Invoke();
    }

    private void OnSeekCompleted(
        MediaPlaybackSession sender,
        object args)
    {
        _ = sender;
        _ = args;
        SeekCompleted?.Invoke();
    }

    private void ThrowIfClosed()
    {
        ObjectDisposedException.ThrowIf(_closed, this);
    }
}

internal sealed class OneShotReleasePlan
{
    private readonly OneShotReleaseStage[] _stages;

    public OneShotReleasePlan(
        params (string Name, string? Prerequisite, Action Release)[] stages)
    {
        _stages = stages
            .Select(stage => new OneShotReleaseStage(
                stage.Name, stage.Prerequisite, stage.Release))
            .ToArray();
        foreach (OneShotReleaseStage stage in _stages)
        {
            if (stage.Prerequisite is not string prerequisite)
                continue;
            if (!_stages.Any(candidate => candidate.Name == prerequisite))
                throw new ArgumentException(
                    "Unknown release prerequisite: " + prerequisite);
        }
    }

    public bool IsComplete => _stages.All(stage => stage.Completed);

    public void Release()
    {
        var failures = new List<Exception>();
        foreach (OneShotReleaseStage stage in _stages)
        {
            if (stage.Completed)
                continue;
            if (stage.Prerequisite is string prerequisite
                && !_stages.Single(candidate => candidate.Name == prerequisite).Completed)
                continue;
            try
            {
                stage.Release();
                stage.Completed = true;
            }
            catch (Exception error)
            {
                failures.Add(new InvalidOperationException(
                    "release stage failed: " + stage.Name, error));
            }
        }

        if (failures.Count != 0)
            throw new AggregateException(
                "windows.audio_player_release_unknown", failures);
    }

    private sealed class OneShotReleaseStage(
        string name,
        string? prerequisite,
        Action release)
    {
        public string Name { get; } = name;
        public string? Prerequisite { get; } = prerequisite;
        public Action Release { get; } = release;
        public bool Completed { get; set; }
    }
}

/// <summary>
/// Prevents the MediaSource wrapper from closing the lease-owned source stream.
/// The adapter returns from Stop only after the runtime closes this wrapper and
/// the MediaPlayer/source; Application then disposes the lease.
/// </summary>
internal sealed class NonClosingStream : Stream
{
    private readonly Stream _inner;
    private bool _disposed;

    public NonClosingStream(Stream inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public override bool CanRead => !_disposed && _inner.CanRead;
    public override bool CanSeek => !_disposed && _inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => _disposed
        ? throw new ObjectDisposedException(nameof(NonClosingStream))
        : _inner.Length;
    public override long Position
    {
        get => _disposed
            ? throw new ObjectDisposedException(nameof(NonClosingStream))
            : _inner.Position;
        set
        {
            ThrowIfDisposed();
            _inner.Position = value;
        }
    }

    public override void Flush() =>
        throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count)
    {
        ThrowIfDisposed();
        return _inner.Read(buffer, offset, count);
    }

    public override int Read(Span<byte> buffer)
    {
        ThrowIfDisposed();
        return _inner.Read(buffer);
    }

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        return _inner.ReadAsync(buffer, offset, count, cancellationToken);
    }

    public override ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return _inner.ReadAsync(buffer, cancellationToken);
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        ThrowIfDisposed();
        return _inner.Seek(offset, origin);
    }

    public override void SetLength(long value) =>
        throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _disposed = true;
        base.Dispose(disposing);
    }

    public override ValueTask DisposeAsync()
    {
        _disposed = true;
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(_disposed, this);
}
