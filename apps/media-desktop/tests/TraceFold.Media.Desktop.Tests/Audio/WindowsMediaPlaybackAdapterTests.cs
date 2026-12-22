using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Services;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Audio;

/// <summary>
/// Fake-runtime definitions for adapter state, dispatch and ownership seams. These
/// tests do not instantiate MediaPlayer or decode/play audio.
/// </summary>
public sealed class WindowsMediaPlaybackAdapterTests
{
    [Fact]
    public async Task Prepare_waits_for_real_open_and_resume_but_never_auto_plays()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var runtime = new FakeRuntime(dispatcher)
        {
            SnapshotValue = new(MediaRuntimePlaybackState.Paused, TimeSpan.Zero, TimeSpan.FromMinutes(2))
        };
        var factory = new FakeRuntimeFactory(runtime);
        await using var adapter = new WindowsMediaPlaybackAdapter(dispatcher, factory);
        await using var lease = new Lease();
        Guid playbackId = Guid.NewGuid();

        AudioPlaybackObservation prepared = await adapter.PrepareAsync(
            playbackId, lease, TimeSpan.FromSeconds(17), token);

        Assert.Equal(playbackId, prepared.PlaybackId);
        Assert.Equal(AudioPlaybackState.Paused, prepared.State);
        Assert.Equal(TimeSpan.FromSeconds(17), prepared.Position);
        Assert.Equal(TimeSpan.FromMinutes(2), prepared.Duration);
        Assert.Equal(1, runtime.SetSourceCalls);
        Assert.Equal("audio/test", runtime.ContentType);
        Assert.Equal(TimeSpan.FromSeconds(17), runtime.Position);
        Assert.Equal(0, runtime.PlayCalls);
        Assert.Equal(0, runtime.SetPlaybackRateCalls);
        Assert.Equal(0, dispatcher.OffDispatchCalls);
        Assert.False(lease.Disposed);

        await adapter.StopAsync(token);

        Assert.Equal(1, runtime.CloseCalls);
        Assert.False(lease.Disposed);
    }

    [Theory]
    [InlineData((int)MediaRuntimeFailureKind.Decoding, AudioPlaybackState.CodecUnknown)]
    [InlineData((int)MediaRuntimeFailureKind.SourceNotSupported, AudioPlaybackState.Unsupported)]
    public async Task Media_failure_classification_is_observed_without_play(
        int failureKind,
        AudioPlaybackState expectedState)
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var runtime = new FakeRuntime(dispatcher)
        {
            OpenFailure = new((MediaRuntimeFailureKind)failureKind)
        };
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher, new FakeRuntimeFactory(runtime));
        await using var lease = new Lease();
        Guid playbackId = Guid.NewGuid();

        AudioPlaybackObservation failed = await adapter.PrepareAsync(
            playbackId, lease, null, token);

        Assert.Equal(playbackId, failed.PlaybackId);
        Assert.Equal(expectedState, failed.State);
        Assert.Equal(AudioErrorCode.PlaybackFailed, failed.ErrorCode);
        Assert.Null(failed.Position);
        Assert.Equal(0, runtime.PlayCalls);

        await adapter.StopAsync(token);
        Assert.False(lease.Disposed);
    }

    [Fact]
    public async Task Play_pause_and_seek_return_measured_runtime_state()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var runtime = new FakeRuntime(dispatcher)
        {
            SnapshotValue = new(
                MediaRuntimePlaybackState.Paused,
                TimeSpan.FromSeconds(3),
                TimeSpan.FromMinutes(1))
        };
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher, new FakeRuntimeFactory(runtime));
        await using var lease = new Lease();
        Guid playbackId = Guid.NewGuid();
        await adapter.PrepareAsync(playbackId, lease, null, token);

        AudioPlaybackObservation playing =
            await adapter.PlayAsync(playbackId, token);
        AudioPlaybackObservation paused =
            await adapter.PauseAsync(playbackId, token);
        AudioPlaybackObservation sought =
            await adapter.SeekAsync(playbackId, TimeSpan.FromSeconds(12), token);

        Assert.Equal(AudioPlaybackState.Playing, playing.State);
        Assert.Equal(AudioPlaybackState.Paused, paused.State);
        Assert.Equal(AudioPlaybackState.Paused, sought.State);
        Assert.Equal(TimeSpan.FromSeconds(12), sought.Position);
        Assert.Equal(TimeSpan.FromMinutes(1), sought.Duration);
        Assert.Equal(1, runtime.PlayCalls);
        Assert.Equal(0, dispatcher.OffDispatchCalls);
    }

    [Fact]
    public async Task Playback_rate_change_is_verified_without_play_or_seek()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var runtime = new FakeRuntime(dispatcher)
        {
            SnapshotValue = new(
                MediaRuntimePlaybackState.Paused,
                TimeSpan.FromSeconds(7),
                TimeSpan.FromMinutes(1))
        };
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher,
            new FakeRuntimeFactory(runtime));
        await using var lease = new Lease();
        Guid playbackId = Guid.NewGuid();
        await adapter.PrepareAsync(
            playbackId,
            lease,
            resumePosition: null,
            token);

        AudioPlaybackRateSettings applied =
            await adapter.SetPlaybackRateAsync(
                playbackId,
                1.25,
                token);

        Assert.Equal(1.25, applied.Rate);
        Assert.Equal(
            1.25,
            runtime.SnapshotValue.PlaybackRate);
        Assert.Equal(0, runtime.PlayCalls);
        Assert.Equal(
            TimeSpan.FromSeconds(7),
            runtime.SnapshotValue.Position);
        Assert.Equal(0, runtime.PauseCalls);

        int rateCalls = runtime.SetPlaybackRateCalls;
        AudioPlaybackObservation paused =
            await adapter.PauseAsync(playbackId, token);
        Assert.Equal(rateCalls, runtime.SetPlaybackRateCalls);
        Assert.Equal(TimeSpan.FromSeconds(7), paused.Position);
        Assert.Equal(0, runtime.PlayCalls);
    }

    [Fact]
    public async Task Retained_playback_rate_is_not_written_before_the_source_opens()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var first = new FakeRuntime(dispatcher);
        var second = new FakeRuntime(dispatcher)
        {
            OpensOnSetSource = false
        };
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher,
            new FakeRuntimeFactory(first, second));
        await using var lease = new Lease();
        Guid firstId = Guid.NewGuid();
        await adapter.PrepareAsync(
            firstId,
            lease,
            resumePosition: null,
            token);
        await adapter.SetPlaybackRateAsync(
            firstId,
            1.5,
            token);
        await adapter.StopAsync(token);

        Task<AudioPlaybackObservation> preparing =
            adapter.PrepareAsync(
                Guid.NewGuid(),
                lease,
                resumePosition: null,
                token);
        await second.SetSourceCalled.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        Assert.Empty(second.SetPlaybackRateRequests);

        second.RaiseOpened();
        AudioPlaybackObservation prepared =
            await preparing.WaitAsync(
                TimeSpan.FromSeconds(5),
                token);

        Assert.Equal(1.5, prepared.PlaybackRate);
        Assert.Single(second.SetPlaybackRateRequests);
    }

    [Fact]
    public async Task Playback_rate_readback_mismatch_reports_no_false_success()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var runtime = new FakeRuntime(dispatcher);
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher,
            new FakeRuntimeFactory(runtime));
        await using var lease = new Lease();
        Guid playbackId = Guid.NewGuid();
        await adapter.PrepareAsync(
            playbackId,
            lease,
            resumePosition: null,
            token);
        runtime.ReportedPlaybackRateOverride = 1.0;

        AudioException failure =
            await Assert.ThrowsAsync<AudioException>(() =>
                adapter.SetPlaybackRateAsync(
                    playbackId,
                    1.5,
                    token));

        Assert.Equal(AudioErrorCode.PlaybackFailed, failure.Code);
        Assert.Equal(
            new AudioPlaybackRateSettings(1.0),
            Assert.IsType<AudioPlaybackRateSettings>(
                failure.Data[
                    "audio.playback_rate.safe_settings"]));
        Assert.Equal(0, runtime.PlayCalls);
        Assert.Equal(0, runtime.PauseCalls);
        Assert.Equal(1, runtime.SetSourceCalls);

        runtime.ReportedPlaybackRateOverride = null;
        AudioPlaybackRateSettings retry =
            await adapter.SetPlaybackRateAsync(
                playbackId,
                1.5,
                token);
        Assert.Equal(1.5, retry.Rate);
    }

    [Fact]
    public async Task Retained_playback_rate_reapplies_to_new_runtime_without_blocking_play_when_unsupported()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var first = new FakeRuntime(dispatcher);
        var second = new FakeRuntime(dispatcher);
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher,
            new FakeRuntimeFactory(first, second));
        await using var lease = new Lease();
        Guid firstId = Guid.NewGuid();
        await adapter.PrepareAsync(
            firstId,
            lease,
            resumePosition: null,
            token);
        await adapter.SetPlaybackRateAsync(
            firstId,
            1.5,
            token);
        await adapter.StopAsync(token);

        Guid secondId = Guid.NewGuid();
        AudioPlaybackObservation prepared =
            await adapter.PrepareAsync(
                secondId,
                lease,
                resumePosition: null,
                token);

        Assert.Equal(1.5, prepared.PlaybackRate);
        Assert.Equal(1.5, second.SnapshotValue.PlaybackRate);
        second.SnapshotValue = second.SnapshotValue with
        {
            PlaybackRate = 1.0
        };
        second.ReportedPlaybackRateOverride = 1.0;

        AudioPlaybackObservation playing =
            await adapter.PlayAsync(secondId, token);

        Assert.Equal(AudioPlaybackState.Playing, playing.State);
        Assert.Equal(1.0, playing.PlaybackRate);
        Assert.Equal(1, second.PlayCalls);
        Assert.Equal(
            [1.5, 1.5, 1.5],
            second.SetPlaybackRateRequests);

        second.ReportedPlaybackRateOverride = null;
        AudioPlaybackRateSettings recovered =
            await adapter.SetPlaybackRateAsync(
                secondId,
                1.5,
                token);
        Assert.Equal(1.5, recovered.Rate);
        Assert.Equal(
            [1.5, 1.5, 1.5, 1.5],
            second.SetPlaybackRateRequests);
    }

    [Fact]
    public async Task Playback_rate_is_reapplied_after_the_runtime_resets_it_on_play()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var first = new FakeRuntime(dispatcher);
        var second = new FakeRuntime(dispatcher)
        {
            ResetPlaybackRateOnPlay = true
        };
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher,
            new FakeRuntimeFactory(first, second));
        await using var lease = new Lease();
        Guid firstId = Guid.NewGuid();
        await adapter.PrepareAsync(
            firstId,
            lease,
            resumePosition: null,
            token);
        await adapter.SetPlaybackRateAsync(
            firstId,
            1.5,
            token);
        await adapter.StopAsync(token);

        Guid secondId = Guid.NewGuid();
        AudioPlaybackObservation prepared =
            await adapter.PrepareAsync(
                secondId,
                lease,
                resumePosition: null,
                token);
        Assert.Equal(AudioPlaybackState.Paused, prepared.State);
        Assert.Equal(1, second.SetSourceCalls);

        AudioPlaybackObservation playing =
            await adapter.PlayAsync(secondId, token);

        Assert.Equal(AudioPlaybackState.Playing, playing.State);
        Assert.Equal(1.5, playing.PlaybackRate);
        Assert.Equal(1, second.PlayCalls);
        Assert.Equal(
            [1.5, 1.5],
            second.SetPlaybackRateRequests);
    }

    [Fact]
    public async Task Playback_rate_observation_updates_while_paused_without_a_position_tick()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var runtime = new FakeRuntime(dispatcher)
        {
            SnapshotValue = new(
                MediaRuntimePlaybackState.Paused,
                TimeSpan.FromSeconds(7),
                TimeSpan.FromMinutes(1))
        };
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher,
            new FakeRuntimeFactory(runtime));
        await using var lease = new Lease();
        var observations =
            new List<AudioPlaybackObservation>();
        adapter.PlaybackChanged += observations.Add;
        Guid playbackId = Guid.NewGuid();
        await adapter.PrepareAsync(
            playbackId,
            lease,
            resumePosition: null,
            token);
        observations.Clear();
        runtime.SnapshotValue = runtime.SnapshotValue with
        {
            PlaybackRate = 1.25
        };

        runtime.RaisePlaybackRateChanged();
        await DrainAsync();

        AudioPlaybackObservation observation =
            Assert.Single(observations);
        Assert.Equal(
            AudioPlaybackObservationKind.PlaybackRateOnly,
            observation.Kind);
        Assert.Equal(1.25, observation.PlaybackRate);
        Assert.Equal(
            TimeSpan.FromSeconds(7),
            observation.Position);
        Assert.Equal(
            MediaRuntimePlaybackState.Paused,
            runtime.SnapshotValue.State);
    }

    [Fact]
    public async Task Playback_rate_only_runtime_event_through_session_does_not_advance_or_record_ended()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var runtime = new FakeRuntime(dispatcher)
        {
            SnapshotValue = new(
                MediaRuntimePlaybackState.Paused,
                TimeSpan.FromSeconds(7),
                TimeSpan.FromMinutes(1),
                PlaybackRate: 2.0)
        };
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher,
            new FakeRuntimeFactory(runtime));
        var lease = new Lease();
        await using var session = new AudioPlaybackSession(
            new SessionAccess(lease),
            adapter);
        AudioQueueEntry entry = new(
            Guid.NewGuid(),
            new AudioAssetReference(
                lease.Version.AssetId,
                lease.Version.MetadataVersion));
        await session.SetQueueAsync(
            [entry],
            entry.EntryId,
            token);
        await session.PlayAsync(token);
        AudioSessionState before = session.GetState();
        int playCalls = runtime.PlayCalls;
        runtime.SnapshotValue = new(
            MediaRuntimePlaybackState.Ended,
            TimeSpan.FromSeconds(60),
            TimeSpan.FromSeconds(60),
            PlaybackRate: 1.25);

        runtime.RaisePlaybackRateChanged();
        await DrainAsync();

        AudioSessionState after = session.GetState();
        Assert.Equal(1.25, after.PlaybackRate);
        Assert.Equal(before.State, after.State);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(before.Duration, after.Duration);
        Assert.Equal(
            before.Queue.CurrentEntryId,
            after.Queue.CurrentEntryId);
        Assert.Equal(
            before.QueueRevision,
            after.QueueRevision);
        Assert.Equal(playCalls, runtime.PlayCalls);
        Assert.False(
            after.Queue.Progress[entry.EntryId].Completed);
    }

    [Fact]
    public async Task Playback_rate_readback_that_is_unavailable_reports_safety_unknown()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var runtime = new FakeRuntime(dispatcher);
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher,
            new FakeRuntimeFactory(runtime));
        await using var lease = new Lease();
        Guid playbackId = Guid.NewGuid();
        await adapter.PrepareAsync(
            playbackId,
            lease,
            resumePosition: null,
            token);
        runtime.PlaybackRateReadbackUnavailable = true;

        AudioException failure =
            await Assert.ThrowsAsync<AudioException>(() =>
                adapter.SetPlaybackRateAsync(
                    playbackId,
                    1.5,
                    token));

        Assert.True(Assert.IsType<bool>(
            failure.Data[
                "audio.playback_rate.safety_unknown"]));
        Assert.Equal(0, runtime.PlayCalls);
        Assert.Equal(0, runtime.PauseCalls);
    }

    [Fact]
    public async Task Volume_precedes_play_and_is_reapplied_to_each_future_runtime()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var first = new FakeRuntime(dispatcher);
        var second = new FakeRuntime(dispatcher);
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher,
            new FakeRuntimeFactory(first, second));
        await using var lease = new Lease();

        AudioPlaybackSettings stored = await adapter.SetVolumeAsync(
            0.25,
            isMuted: true,
            token);
        Assert.Equal(new AudioPlaybackSettings(0.25, true), stored);
        Assert.Equal(0, first.SetVolumeCalls);

        Guid firstId = Guid.NewGuid();
        await adapter.PrepareAsync(firstId, lease, null, token);
        Assert.Equal(2, first.SetVolumeCalls);
        Assert.Equal(0.25, first.SnapshotValue.Volume);
        Assert.True(first.SnapshotValue.IsMuted);

        await adapter.PlayAsync(firstId, token);
        Assert.Equal(3, first.SetVolumeCalls);
        await adapter.PauseAsync(firstId, token);
        Assert.Equal(3, first.SetVolumeCalls);
        Assert.Equal(1, first.PauseCalls);
        await adapter.StopAsync(token);

        Guid secondId = Guid.NewGuid();
        await adapter.PrepareAsync(secondId, lease, null, token);
        Assert.Equal(2, second.SetVolumeCalls);
        Assert.Equal(0.25, second.SnapshotValue.Volume);
        Assert.True(second.SnapshotValue.IsMuted);
        Assert.Equal(0, second.PlayCalls);
    }

    [Fact]
    public async Task Prepare_rejects_unverified_volume_before_opening_the_source()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var runtime = new FakeRuntime(dispatcher);
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher,
            new FakeRuntimeFactory(runtime));
        await using var lease = new Lease();
        await adapter.SetVolumeAsync(0.25, isMuted: true, token);
        runtime.ReportedVolumeOverride = 0.5;

        AudioException failure =
            await Assert.ThrowsAsync<AudioException>(() =>
                adapter.PrepareAsync(
                    Guid.NewGuid(),
                    lease,
                    resumePosition: null,
                    token));

        Assert.Equal(AudioErrorCode.PlaybackFailed, failure.Code);
        Assert.Equal(0, runtime.SetSourceCalls);
        Assert.Equal(0, runtime.PlayCalls);
        await adapter.StopAsync(token);
    }

    [Fact]
    public async Task Play_refuses_to_start_when_volume_readback_does_not_match()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var runtime = new FakeRuntime(dispatcher);
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher,
            new FakeRuntimeFactory(runtime));
        await using var lease = new Lease();
        await adapter.SetVolumeAsync(0.25, isMuted: true, token);
        Guid playbackId = Guid.NewGuid();
        await adapter.PrepareAsync(
            playbackId,
            lease,
            resumePosition: null,
            token);
        runtime.ReportedVolumeOverride = 0.75;

        AudioException failure =
            await Assert.ThrowsAsync<AudioException>(() =>
                adapter.PlayAsync(playbackId, token));

        Assert.Equal(AudioErrorCode.PlaybackFailed, failure.Code);
        Assert.Equal(0, runtime.PlayCalls);
        await adapter.StopAsync(token);
    }

    [Fact]
    public async Task Mute_and_unmute_keep_the_runtime_muted_until_the_value_is_applied()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var runtime = new FakeRuntime(dispatcher);
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher,
            new FakeRuntimeFactory(runtime));
        await using var lease = new Lease();
        await adapter.PrepareAsync(
            Guid.NewGuid(),
            lease,
            resumePosition: null,
            token);
        runtime.SetVolumeRequests.Clear();

        await adapter.SetVolumeAsync(0.35, isMuted: true, token);
        Assert.Equal(
            [
                new AudioPlaybackSettings(1.0, true),
                new AudioPlaybackSettings(0.35, true)
            ],
            runtime.SetVolumeRequests);

        runtime.SetVolumeRequests.Clear();
        await adapter.SetVolumeAsync(0.35, isMuted: false, token);
        Assert.Equal(
            [
                new AudioPlaybackSettings(0.35, true),
                new AudioPlaybackSettings(0.35, false)
            ],
            runtime.SetVolumeRequests);
    }

    [Fact]
    public async Task Volume_failure_keeps_a_safe_muted_state_before_play()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var runtime = new FakeRuntime(dispatcher);
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher,
            new FakeRuntimeFactory(runtime));
        await using var lease = new Lease();
        Guid playbackId = Guid.NewGuid();
        await adapter.PrepareAsync(playbackId, lease, null, token);
        runtime.SetVolumeFailuresRemaining = 1;

        AudioException failure =
            await Assert.ThrowsAsync<AudioException>(() =>
                adapter.SetVolumeAsync(
                    0.8,
                    isMuted: false,
                    token));

        Assert.Equal(AudioErrorCode.PlaybackFailed, failure.Code);
        Assert.Equal(1.0, runtime.SnapshotValue.Volume);
        Assert.False(runtime.SnapshotValue.IsMuted);
        Assert.Equal(
            new AudioPlaybackSettings(1.0, false),
            Assert.IsType<AudioPlaybackSettings>(
                failure.Data["audio.volume.safe_settings"]));

        AudioPlaybackObservation playing =
            await adapter.PlayAsync(playbackId, token);
        Assert.Equal(AudioPlaybackState.Playing, playing.State);
        Assert.False(runtime.SnapshotValue.IsMuted);
        Assert.Equal(1, runtime.PlayCalls);
    }

    [Fact]
    public async Task Unverified_failed_volume_recovery_keeps_future_play_muted()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var runtime = new FakeRuntime(dispatcher);
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher,
            new FakeRuntimeFactory(runtime));
        await using var lease = new Lease();
        Guid playbackId = Guid.NewGuid();
        await adapter.PrepareAsync(
            playbackId,
            lease,
            resumePosition: null,
            token);
        runtime.SetVolumeFailuresRemaining = 2;

        AudioException failure =
            await Assert.ThrowsAsync<AudioException>(() =>
                adapter.SetVolumeAsync(
                    0.8,
                    isMuted: false,
                    token));

        Assert.Equal(AudioErrorCode.PlaybackFailed, failure.Code);
        Assert.True(Assert.IsType<bool>(
            failure.Data["audio.volume.safety_unknown"]));
        Assert.False(runtime.SnapshotValue.IsMuted);

        AudioPlaybackObservation playing =
            await adapter.PlayAsync(playbackId, token);
        Assert.Equal(AudioPlaybackState.Playing, playing.State);
        Assert.True(runtime.SnapshotValue.IsMuted);
        Assert.Equal(1, runtime.PlayCalls);
    }

    [Fact]
    public async Task Late_events_from_a_previous_playback_are_rejected()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var first = new FakeRuntime(dispatcher);
        var second = new FakeRuntime(dispatcher);
        var factory = new FakeRuntimeFactory(first, second);
        await using var adapter = new WindowsMediaPlaybackAdapter(dispatcher, factory);
        await using var lease = new Lease();
        var observations = new List<AudioPlaybackObservation>();
        adapter.PlaybackChanged += observation =>
        {
            dispatcher.RequireDispatch();
            observations.Add(observation);
        };

        Guid firstId = Guid.NewGuid();
        await adapter.PrepareAsync(firstId, lease, null, token);
        first.AutoCompleteSeek = false;
        using var canceledSeek = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<AudioPlaybackObservation> pendingFirstSeek =
            adapter.SeekAsync(firstId, TimeSpan.FromSeconds(4), canceledSeek.Token);
        await first.SeekCalled.Task.WaitAsync(token);
        canceledSeek.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pendingFirstSeek);
        await adapter.StopAsync(token);

        Guid secondId = Guid.NewGuid();
        await adapter.PrepareAsync(secondId, lease, null, token);
        first.RaisePlaybackStateChanged();
        first.RaisePositionChanged(TimeSpan.FromSeconds(1));
        first.RaiseNaturalDurationChanged(TimeSpan.FromSeconds(2));
        first.RaisePlaybackEnded();
        second.RaisePlaybackStateChanged();
        second.RaisePositionChanged(TimeSpan.FromSeconds(12));
        second.RaiseNaturalDurationChanged(TimeSpan.FromSeconds(90));
        second.RaisePlaybackEnded();
        await DrainAsync();

        Assert.Equal(4, observations.Count);
        Assert.All(observations, item => Assert.Equal(secondId, item.PlaybackId));
        Assert.DoesNotContain(observations, item => item.PlaybackId == firstId);
        Assert.Equal(AudioPlaybackState.Buffering, observations[0].State);
        Assert.Equal(TimeSpan.FromSeconds(12), observations[1].Position);
        Assert.Equal(TimeSpan.FromSeconds(90), observations[2].Duration);
        Assert.Equal(AudioPlaybackState.Ended, observations[3].State);

        second.AutoCompleteSeek = false;
        Task<AudioPlaybackObservation> pendingSecondSeek =
            adapter.SeekAsync(secondId, TimeSpan.FromSeconds(6), token);
        await second.SeekCalled.Task.WaitAsync(token);
        first.RaiseSeekCompleted();
        first.RaiseFailed(new(MediaRuntimeFailureKind.Decoding));
        Assert.False(pendingSecondSeek.IsCompleted);
        await DrainAsync();
        Assert.Equal(4, observations.Count);

        second.RaiseFailed(new(MediaRuntimeFailureKind.SourceNotSupported));
        AudioPlaybackObservation failedSeek =
            await pendingSecondSeek.WaitAsync(token);
        Assert.Equal(AudioPlaybackState.Unsupported, failedSeek.State);
        Assert.Equal(AudioErrorCode.PlaybackFailed, failedSeek.ErrorCode);

        second.RaiseSeekCompleted();
        await DrainAsync();
        AudioPlaybackObservation failedPause =
            await adapter.PauseAsync(secondId, token);
        Assert.Equal(AudioPlaybackState.Unsupported, failedPause.State);
        Assert.Equal(AudioErrorCode.PlaybackFailed, failedPause.ErrorCode);
        Assert.Equal(0, second.PauseCalls);
    }

    [Fact]
    public async Task Cancellation_during_open_can_be_followed_by_stop_without_disposing_the_lease()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var runtime = new FakeRuntime(dispatcher) { OpensOnSetSource = false };
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher, new FakeRuntimeFactory(runtime));
        await using var lease = new Lease();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);

        Task<AudioPlaybackObservation> preparing = adapter.PrepareAsync(
            Guid.NewGuid(), lease, null, cancellation.Token);
        await runtime.SetSourceCalled.Task.WaitAsync(token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => preparing);
        await adapter.StopAsync(token);

        Assert.Equal(1, runtime.CloseCalls);
        Assert.False(lease.Disposed);
        Assert.Equal(0, runtime.PlayCalls);
    }

    [Fact]
    public async Task Failed_close_is_retried_with_one_shot_stages_and_never_disposes_the_lease()
    {
        var token = TestContext.Current.CancellationToken;
        var dispatcher = new ImmediateDispatcher();
        var runtime = new FakeRuntime(dispatcher)
        {
            CloseFailuresRemaining = 1
        };
        await using var adapter = new WindowsMediaPlaybackAdapter(
            dispatcher, new FakeRuntimeFactory(runtime));
        await using var lease = new Lease();
        await adapter.PrepareAsync(Guid.NewGuid(), lease, null, token);

        await Assert.ThrowsAsync<AggregateException>(() => adapter.StopAsync(token));
        Assert.Equal(1, runtime.CloseCalls);
        Assert.False(lease.Disposed);

        await adapter.StopAsync(token);
        Assert.Equal(2, runtime.CloseCalls);
        Assert.False(lease.Disposed);

        int detachCalls = 0;
        int sourceDetachCalls = 0;
        int playerCalls = 0;
        int sourceCalls = 0;
        int randomAccessCalls = 0;
        int borrowedStreamCalls = 0;
        bool failSourceOnce = true;
        var releasePlan = new OneShotReleasePlan(
            ("detach", null, () => detachCalls++),
            ("source-detach", null, () => sourceDetachCalls++),
            ("player", null, () => playerCalls++),
            ("media-source", "player", () =>
            {
                sourceCalls++;
                if (failSourceOnce)
                {
                    failSourceOnce = false;
                    throw new IOException("fixture.source_cleanup_failed");
                }
            }),
            ("random-access", "media-source", () => randomAccessCalls++),
            ("borrowed-stream", "random-access", () => borrowedStreamCalls++));

        Assert.Throws<AggregateException>(releasePlan.Release);
        Assert.Equal(1, detachCalls);
        Assert.Equal(1, sourceDetachCalls);
        Assert.Equal(1, playerCalls);
        Assert.Equal(1, sourceCalls);
        Assert.Equal(0, randomAccessCalls);
        Assert.Equal(0, borrowedStreamCalls);
        Assert.False(releasePlan.IsComplete);

        releasePlan.Release();
        Assert.Equal(1, detachCalls);
        Assert.Equal(1, sourceDetachCalls);
        Assert.Equal(1, playerCalls);
        Assert.Equal(2, sourceCalls);
        Assert.Equal(1, randomAccessCalls);
        Assert.Equal(1, borrowedStreamCalls);
        Assert.True(releasePlan.IsComplete);
    }

    [Fact]
    public async Task Disposing_the_non_owning_stream_wrapper_does_not_close_the_lease_stream()
    {
        var content = new MemoryStream([1, 2, 3], writable: false);
        var wrapper = new NonClosingStream(content);

        await wrapper.DisposeAsync();

        Assert.True(content.CanRead);
        Assert.Equal(3, content.Length);
        Assert.Equal(1, content.ReadByte());
    }

    private static async Task DrainAsync()
    {
        for (int attempt = 0; attempt < 5; attempt++)
            await Task.Yield();
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        private int _dispatchDepth;
        public int OffDispatchCalls { get; private set; }

        public void Enqueue(Action callback)
        {
            ArgumentNullException.ThrowIfNull(callback);
            _dispatchDepth++;
            try
            {
                callback();
            }
            finally
            {
                _dispatchDepth--;
            }
        }

        public void RequireDispatch()
        {
            if (_dispatchDepth == 0)
                OffDispatchCalls++;
        }
    }

    private sealed class FakeRuntimeFactory(params FakeRuntime[] runtimes)
        : IWindowsMediaPlaybackRuntimeFactory
    {
        private readonly Queue<FakeRuntime> _runtimes = new(runtimes);

        public IWindowsMediaPlaybackRuntime Create()
        {
            if (!_runtimes.TryDequeue(out FakeRuntime? runtime))
                throw new InvalidOperationException("fixture.runtime_exhausted");
            runtime.Dispatcher.RequireDispatch();
            return runtime;
        }
    }

    private sealed class FakeRuntime(ImmediateDispatcher dispatcher)
        : IWindowsMediaPlaybackRuntime
    {
        public event Action? Opened;
        public event Action<MediaRuntimeFailure>? Failed;
        public event Action? PlaybackStateChanged;
        public event Action? PositionChanged;
        public event Action? NaturalDurationChanged;
        public event Action? PlaybackRateChanged;
        public event Action? PlaybackEnded;
        public event Action? SeekCompleted;

        public ImmediateDispatcher Dispatcher { get; } = dispatcher;
        public TaskCompletionSource SetSourceCalled { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool OpensOnSetSource { get; init; } = true;
        public bool AutoCompleteSeek { get; set; } = true;
        public MediaRuntimeFailure? OpenFailure { get; init; }
        public TaskCompletionSource SeekCalled { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public MediaRuntimeSnapshot SnapshotValue { get; set; } =
            new(MediaRuntimePlaybackState.Paused, TimeSpan.Zero, TimeSpan.FromMinutes(1));
        public TimeSpan Position { get; private set; }
        public int SetSourceCalls { get; private set; }
        public int PlayCalls { get; private set; }
        public int PauseCalls { get; private set; }
        public int SetVolumeCalls { get; private set; }
        public List<AudioPlaybackSettings> SetVolumeRequests { get; } = [];
        public int SetPlaybackRateCalls { get; private set; }
        public List<double> SetPlaybackRateRequests { get; } = [];
        public int CloseCalls { get; private set; }
        public int CloseFailuresRemaining { get; set; }
        public string? ContentType { get; private set; }
        public int SetVolumeFailuresRemaining { get; set; }
        public int SetPlaybackRateFailuresRemaining { get; set; }
        public bool PlaybackRateReadbackUnavailable { get; set; }
        public bool ResetPlaybackRateOnPlay { get; set; }
        public int SnapshotFailuresRemaining { get; set; }
        public double? ReportedVolumeOverride { get; set; }
        public bool? ReportedMutedOverride { get; set; }
        public double? ReportedPlaybackRateOverride { get; set; }

        public void SetSource(Stream content, string? contentType)
        {
            Dispatcher.RequireDispatch();
            ArgumentNullException.ThrowIfNull(content);
            SetSourceCalls++;
            ContentType = contentType;
            SetSourceCalled.TrySetResult();
            if (OpenFailure is MediaRuntimeFailure failure)
            {
                Failed?.Invoke(failure);
                return;
            }

            if (OpensOnSetSource)
                Opened?.Invoke();
        }

        public void Play()
        {
            Dispatcher.RequireDispatch();
            PlayCalls++;
            SnapshotValue = SnapshotValue with
            {
                State = MediaRuntimePlaybackState.Playing,
                PlaybackRate = ResetPlaybackRateOnPlay
                    ? AudioPlaybackRateOptions.Default
                    : SnapshotValue.PlaybackRate
            };
        }

        public void Pause()
        {
            Dispatcher.RequireDispatch();
            PauseCalls++;
            SnapshotValue = SnapshotValue with
            {
                State = MediaRuntimePlaybackState.Paused
            };
        }

        public void Seek(TimeSpan position)
        {
            Dispatcher.RequireDispatch();
            Position = position;
            SnapshotValue = SnapshotValue with
            {
                Position = position
            };
            SeekCalled.TrySetResult();
            if (AutoCompleteSeek)
                SeekCompleted?.Invoke();
        }

        public void SetVolume(double volume, bool isMuted)
        {
            Dispatcher.RequireDispatch();
            SetVolumeCalls++;
            SetVolumeRequests.Add(
                new AudioPlaybackSettings(volume, isMuted));
            if (SetVolumeFailuresRemaining > 0)
            {
                SetVolumeFailuresRemaining--;
                throw new AudioException(AudioErrorCode.PlaybackFailed);
            }
            SnapshotValue = SnapshotValue with
            {
                Volume = ReportedVolumeOverride ?? volume,
                IsMuted = ReportedMutedOverride ?? isMuted
            };
        }

        public void SetPlaybackRate(double rate)
        {
            Dispatcher.RequireDispatch();
            SetPlaybackRateCalls++;
            SetPlaybackRateRequests.Add(rate);
            if (SetPlaybackRateFailuresRemaining > 0)
            {
                SetPlaybackRateFailuresRemaining--;
                throw new AudioException(
                    AudioErrorCode.PlaybackFailed);
            }
            SnapshotValue = SnapshotValue with
            {
                PlaybackRate =
                    ReportedPlaybackRateOverride ?? rate
            };
        }

        public MediaRuntimeSnapshot Snapshot()
        {
            Dispatcher.RequireDispatch();
            if (SnapshotFailuresRemaining > 0)
            {
                SnapshotFailuresRemaining--;
                throw new AudioException(AudioErrorCode.PlaybackFailed);
            }
            return PlaybackRateReadbackUnavailable
                ? SnapshotValue with { PlaybackRate = null }
                : SnapshotValue;
        }

        public void Close()
        {
            Dispatcher.RequireDispatch();
            CloseCalls++;
            if (CloseFailuresRemaining > 0)
            {
                CloseFailuresRemaining--;
                throw new AggregateException(
                    "fixture.release_unknown",
                    new IOException("fixture.close_failed"));
            }
        }

        public void RaisePlaybackStateChanged()
        {
            SnapshotValue = SnapshotValue with
            {
                State = MediaRuntimePlaybackState.Buffering
            };
            PlaybackStateChanged?.Invoke();
        }

        public void RaiseOpened()
        {
            Opened?.Invoke();
        }

        public void RaisePositionChanged(TimeSpan position)
        {
            SnapshotValue = SnapshotValue with
            {
                Position = position
            };
            PositionChanged?.Invoke();
        }

        public void RaiseNaturalDurationChanged(TimeSpan duration)
        {
            SnapshotValue = SnapshotValue with
            {
                Duration = duration
            };
            NaturalDurationChanged?.Invoke();
        }

        public void RaisePlaybackRateChanged()
        {
            PlaybackRateChanged?.Invoke();
        }

        public void RaisePlaybackEnded()
        {
            SnapshotValue = SnapshotValue with
            {
                State = MediaRuntimePlaybackState.Ended
            };
            PlaybackEnded?.Invoke();
        }

        public void RaiseFailed(MediaRuntimeFailure failure)
        {
            Failed?.Invoke(failure);
        }

        public void RaiseSeekCompleted()
        {
            SeekCompleted?.Invoke();
        }
    }

    private sealed class Lease : IAudioSourceLease
    {
        public AudioSpaceBinding Binding { get; } = new(
            WriterSessionReference.ForLegacy(
                new LegacyOwnerInstanceId(Guid.NewGuid()),
                Guid.NewGuid(),
                Guid.NewGuid()),
            new RootIdentity(
                1,
                "00000000000000000000000000000001"),
            Path.Combine(AppContext.BaseDirectory, "audio.db"),
            Path.Combine(AppContext.BaseDirectory, "audio-library"));

        public AudioSourceVersion Version { get; } = new(
            Guid.NewGuid(),
            1,
            new string('A', 64),
            3);

        public Stream Content { get; } =
            new MemoryStream([1, 2, 3], writable: false);

        public string? ContentType => "audio/test";
        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return Content.DisposeAsync();
        }
    }

    private sealed class SessionAccess(Lease lease)
        : IAudioSourceAccess
    {
        public AudioSpaceBinding Binding => lease.Binding;

        public Task<IAudioSourceLease> OpenAsync(
            AudioAssetReference asset,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(asset.AssetId, lease.Version.AssetId);
            Assert.Equal(
                asset.ExpectedMetadataVersion,
                lease.Version.MetadataVersion);
            return Task.FromResult<IAudioSourceLease>(lease);
        }
    }
}
