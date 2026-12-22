using System.Reflection;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Audio;

/// <summary>Pure supplied access/player observations and MemoryStream; no OS, DB, codec or actual playback proof.</summary>
public sealed class AudioPlaybackSessionTests
{
    [Fact]
    public async Task Application_hub_reuses_a_space_across_pages_and_keeps_other_queues_independent()
    {
        var token = TestContext.Current.CancellationToken;
        await using var hub = new AudioSessionHub();
        var a = new Access(Binding("a")); var b = new Access(Binding("b"));
        var playerA = new Player(); var playerB = new Player();
        AudioPlaybackSession firstPage = hub.GetOrCreate(a, () => playerA);
        AudioQueueEntry entry = Entry();
        await firstPage.SetQueueAsync([entry], entry.EntryId, token);
        AudioPlaybackSession nextPage = hub.GetOrCreate(new Access(a.Binding),
            () => throw new InvalidOperationException("fixture.page_must_not_recreate_adapter"));
        AudioPlaybackSession other = hub.GetOrCreate(b, () => playerB);

        Assert.Same(firstPage, nextPage);
        Assert.Single(nextPage.GetState().Queue.Entries);
        Assert.Empty(other.GetState().Queue.Entries);
        Assert.Equal(SpaceIdentityState.LegacyUnassigned, firstPage.Binding.IdentityState);
        Assert.Null(firstPage.Binding.ManagedSpaceId);
        Assert.Equal(0, a.OpenCalls);
        await hub.CloseSpaceAsync(a.Binding, token);
        Assert.True(playerA.Disposed);
        Assert.False(playerB.Disposed);
    }

    [Fact]
    public async Task Volume_and_mute_are_session_local_and_do_not_mutate_queue_or_playback()
    {
        var token = TestContext.Current.CancellationToken;
        var playerA = new Player();
        var playerB = new Player();
        await using var sessionA = new AudioPlaybackSession(
            new Access(Binding("volume-a")),
            playerA);
        await using var sessionB = new AudioPlaybackSession(
            new Access(Binding("volume-b")),
            playerB);
        AudioQueueEntry entry = Entry();
        await sessionA.SetQueueAsync([entry], entry.EntryId, token);
        AudioSessionState before = sessionA.GetState();

        await sessionA.SetVolumeAsync(0.25, isMuted: true, token);

        AudioSessionState changed = sessionA.GetState();
        Assert.Equal(0.25, changed.Volume);
        Assert.True(changed.IsMuted);
        Assert.Equal(before.QueueRevision, changed.QueueRevision);
        Assert.Equal(before.Queue.CurrentEntryId, changed.Queue.CurrentEntryId);
        Assert.Equal(before.Queue.Entries, changed.Queue.Entries);
        Assert.Equal(before.State, changed.State);
        Assert.Equal(before.Position, changed.Position);
        Assert.Equal(1.0, sessionB.GetState().Volume);
        Assert.False(sessionB.GetState().IsMuted);

        await sessionA.SetVolumeAsync(0, isMuted: false, token);
        Assert.Equal(0, sessionA.GetState().Volume);
        Assert.False(sessionA.GetState().IsMuted);
        await sessionA.SetVolumeAsync(0.25, isMuted: false, token);
        await sessionA.SetVolumeAsync(0.25, isMuted: true, token);
        await sessionA.SetVolumeAsync(0.25, isMuted: false, token);
        Assert.Equal(0.25, sessionA.GetState().Volume);
        Assert.False(sessionA.GetState().IsMuted);
        Assert.Equal(0, playerA.PrepareCalls);
        Assert.Equal(0, playerA.PlayCalls);
    }

    [Fact]
    public async Task Concurrent_volume_requests_apply_in_session_serial_order()
    {
        var token = TestContext.Current.CancellationToken;
        var firstStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var applied = new List<AudioPlaybackSettings>();
        var player = new Player
        {
            VolumeHook = async (volume, muted, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (applied.Count == 0)
                {
                    firstStarted.TrySetResult();
                    await releaseFirst.Task.WaitAsync(cancellationToken);
                }
                var value = new AudioPlaybackSettings(volume, muted);
                applied.Add(value);
                return value;
            }
        };
        await using var session = new AudioPlaybackSession(
            new Access(Binding("volume-serial")),
            player);

        Task first = session.SetVolumeAsync(0.2, true, token);
        await firstStarted.Task.WaitAsync(token);
        Task second = session.SetVolumeAsync(0.8, false, token);
        releaseFirst.TrySetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(
            [
                new AudioPlaybackSettings(0.2, true),
                new AudioPlaybackSettings(0.8, false)
            ],
            applied);
        Assert.Equal(0.8, session.GetState().Volume);
        Assert.False(session.GetState().IsMuted);
    }

    [Fact]
    public async Task Playback_rate_uses_the_published_ticket_and_changes_no_transport_fact()
    {
        var token = TestContext.Current.CancellationToken;
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            new Access(Binding("rate-ticket")),
            player);
        AudioQueueEntry entry = Entry();
        await session.SetQueueAsync(
            [entry],
            entry.EntryId,
            token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(17));
        AudioStateTransportPublication publication =
            session.CaptureStateWithTransportTicket();
        AudioTransportTicket ticket = Assert.IsType<AudioTransportTicket>(
            publication.Ticket);
        AudioSessionState before = publication.State;
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        int seekCalls = player.SeekCalls;
        int volumeCalls = player.VolumeCalls;

        await session.SetPlaybackRateAsync(
            ticket,
            1.25,
            token);

        AudioSessionState after = session.GetState();
        Assert.True(session.SupportsPlaybackRate);
        Assert.True(session.CanSetPlaybackRate);
        Assert.Equal(1.25, after.PlaybackRate);
        Assert.Equal(1, player.PlaybackRateCalls);
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(before.Queue.CurrentEntryId, after.Queue.CurrentEntryId);
        Assert.Equal(before.Queue.Entries, after.Queue.Entries);
        Assert.Equal(before.State, after.State);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(before.Volume, after.Volume);
        Assert.Equal(before.IsMuted, after.IsMuted);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(seekCalls, player.SeekCalls);
        Assert.Equal(volumeCalls, player.VolumeCalls);
    }

    [Fact]
    public async Task Playback_rate_readback_failure_keeps_the_confirmed_runtime_value()
    {
        var token = TestContext.Current.CancellationToken;
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            new Access(Binding("rate-failure")),
            player);
        AudioQueueEntry entry = Entry();
        await session.SetQueueAsync(
            [entry],
            entry.EntryId,
            token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Paused,
            TimeSpan.FromSeconds(4));
        AudioTransportTicket ticket =
            Assert.IsType<AudioTransportTicket>(
                session.CaptureStateWithTransportTicket().Ticket);
        player.PlaybackRateHook = (_, _, _) =>
        {
            var failure = new AudioException(
                AudioErrorCode.PlaybackFailed);
            failure.Data["audio.playback_rate.safe_settings"] =
                new AudioPlaybackRateSettings(1.0);
            return Task.FromException<AudioPlaybackRateSettings>(
                failure);
        };

        AudioException exception =
            await Assert.ThrowsAsync<AudioException>(() =>
                session.SetPlaybackRateAsync(
                    ticket,
                    1.5,
                    token));

        Assert.Equal(
            AudioErrorCode.PlaybackFailed,
            exception.Code);
        Assert.Equal(1.0, session.GetState().PlaybackRate);
        Assert.Equal(
            AudioPlaybackState.Paused,
            session.GetState().State);
        Assert.Equal(1, player.PlayCalls);
        Assert.Equal(0, player.SeekCalls);
    }

    [Fact]
    public async Task Playback_rate_unknown_failure_is_not_reported_as_a_fake_actual_value()
    {
        var token = TestContext.Current.CancellationToken;
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            new Access(Binding("rate-unknown")),
            player);
        AudioQueueEntry entry = Entry();
        await session.SetQueueAsync(
            [entry],
            entry.EntryId,
            token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Paused,
            TimeSpan.FromSeconds(5));
        AudioTransportTicket ticket =
            Assert.IsType<AudioTransportTicket>(
                session.CaptureStateWithTransportTicket().Ticket);
        player.PlaybackRateHook = (_, _, _) =>
        {
            var failure = new InvalidOperationException(
                "fixture.rate_unknown");
            failure.Data["audio.playback_rate.safety_unknown"] =
                true;
            return Task.FromException<AudioPlaybackRateSettings>(
                failure);
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.SetPlaybackRateAsync(
                ticket,
                1.25,
                token));

        Assert.Null(session.GetState().PlaybackRate);
        Assert.Equal(
            AudioPlaybackState.Paused,
            session.GetState().State);

        player.PlaybackRateHook = (_, rate, _) =>
        {
            player.PlaybackRate = rate;
            return Task.FromResult(
                new AudioPlaybackRateSettings(rate));
        };
        await session.SetPlaybackRateAsync(
            ticket,
            1.25,
            token);
        Assert.Equal(1.25, session.GetState().PlaybackRate);
    }

    [Fact]
    public async Task Playback_rate_only_observation_ignores_ended_and_position_payload()
    {
        var token = TestContext.Current.CancellationToken;
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            new Access(Binding("rate-only")),
            player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        await session.SetQueueAsync(
            [first, second],
            first.EntryId,
            token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(7));
        AudioSessionState before = session.GetState();
        int playCalls = player.PlayCalls;

        player.Emit(new AudioPlaybackObservation(
            player.CurrentPlaybackId,
            AudioPlaybackState.Ended,
            TimeSpan.FromSeconds(60),
            TimeSpan.FromSeconds(60),
            PlaybackRate: 1.25,
            Kind: AudioPlaybackObservationKind.PlaybackRateOnly));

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
        Assert.Equal(
            TimeSpan.FromSeconds(7),
            after.Queue.Progress[first.EntryId].Position);
        Assert.False(
            after.Queue.Progress[first.EntryId].Completed);
        Assert.Equal(playCalls, player.PlayCalls);
    }

    [Fact]
    public async Task Unreadable_full_rate_clears_old_value_and_next_track_can_restore_it()
    {
        var token = TestContext.Current.CancellationToken;
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            new Access(Binding("rate-unreadable")),
            player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        await session.SetQueueAsync(
            [first, second],
            first.EntryId,
            token);
        await session.PlayAsync(token);
        player.Emit(new AudioPlaybackObservation(
            player.CurrentPlaybackId,
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(1),
            TimeSpan.FromSeconds(60),
            PlaybackRate: 2.0));
        player.Emit(new AudioPlaybackObservation(
            player.CurrentPlaybackId,
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(2),
            TimeSpan.FromSeconds(60)));

        Assert.Null(session.GetState().PlaybackRate);

        player.PrepareHook = (playbackId, _) =>
            Task.FromResult(new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Paused,
                TimeSpan.Zero,
                TimeSpan.FromSeconds(60)));
        player.PlayHook = (playbackId, _) =>
            Task.FromResult(new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Playing,
                TimeSpan.Zero,
                TimeSpan.FromSeconds(60)));
        await session.NextAsync(token);

        Assert.Equal(
            second.EntryId,
            session.GetState().Queue.CurrentEntryId);
        Assert.Null(session.GetState().PlaybackRate);

        AudioTransportTicket ticket =
            Assert.IsType<AudioTransportTicket>(
                session.CaptureStateWithTransportTicket().Ticket);
        player.PlaybackRateHook = (_, rate, _) =>
        {
            player.PlaybackRate = rate;
            return Task.FromResult(
                new AudioPlaybackRateSettings(rate));
        };
        await session.SetPlaybackRateAsync(
            ticket,
            1.25,
            token);
        Assert.Equal(1.25, session.GetState().PlaybackRate);
    }

    [Fact]
    public async Task Playback_rate_is_shared_by_the_session_and_reset_by_a_new_session()
    {
        var token = TestContext.Current.CancellationToken;
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            new Access(Binding("rate-shared")),
            player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        await session.SetQueueAsync(
            [first, second],
            first.EntryId,
            token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(2));
        AudioTransportTicket ticket =
            Assert.IsType<AudioTransportTicket>(
                session.CaptureStateWithTransportTicket().Ticket);
        await session.SetPlaybackRateAsync(
            ticket,
            1.5,
            token);

        await session.NextAsync(token);

        AudioSessionState next = session.GetState();
        Assert.Equal(second.EntryId, next.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, next.State);
        Assert.Equal(1.5, next.PlaybackRate);

        await using var other = new AudioPlaybackSession(
            new Access(Binding("rate-other")),
            new Player());
        Assert.Equal(
            AudioPlaybackRateOptions.Default,
            other.GetState().PlaybackRate);
        Assert.Equal(2, player.PrepareCalls);
        Assert.Equal(2, player.PlayCalls);
    }

    [Fact]
    public async Task Playback_rate_rejects_an_old_playback_ticket_without_side_effects()
    {
        var token = TestContext.Current.CancellationToken;
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            new Access(Binding("rate-stale")),
            player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        await session.SetQueueAsync(
            [first, second],
            first.EntryId,
            token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(3));
        AudioTransportTicket stale =
            Assert.IsType<AudioTransportTicket>(
                session.CaptureStateWithTransportTicket().Ticket);
        await session.SelectAsync(second.EntryId, play: true, token);
        int rateCalls = player.PlaybackRateCalls;
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;

        AudioException exception =
            await Assert.ThrowsAsync<AudioException>(() =>
                session.SetPlaybackRateAsync(
                    stale,
                    2.0,
                    token));

        Assert.Equal(AudioErrorCode.StateInvalid, exception.Code);
        Assert.Equal(rateCalls, player.PlaybackRateCalls);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(second.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(
            AudioPlaybackRateOptions.Default,
            session.GetState().PlaybackRate);
    }

    [Fact]
    public async Task Pending_rate_change_does_not_displace_auto_advance_after_ended()
    {
        var token = TestContext.Current.CancellationToken;
        var rateStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            new Access(Binding("rate-ended")),
            player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        await session.SetQueueAsync(
            [first, second],
            first.EntryId,
            token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(59));
        AudioTransportTicket ticket =
            Assert.IsType<AudioTransportTicket>(
                session.CaptureStateWithTransportTicket().Ticket);
        player.PlaybackRateHook =
            async (_, rate, cancellationToken) =>
            {
                rateStarted.TrySetResult();
                await releaseRate.Task.WaitAsync(cancellationToken);
                player.PlaybackRate = rate;
                return new AudioPlaybackRateSettings(rate);
            };

        Task? rateTask = null;
        try
        {
            rateTask = session.SetPlaybackRateAsync(
                ticket,
                1.5,
                token);
            await rateStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                token);
            player.Emit(
                AudioPlaybackState.Ended,
                TimeSpan.FromSeconds(60));
        }
        finally
        {
            releaseRate.TrySetResult();
        }
        await rateTask!.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);

        await WaitUntilAsync(
            () => session.GetState().Queue.CurrentEntryId
                == second.EntryId
                && session.GetState().State
                    == AudioPlaybackState.Playing,
            token);
        AudioSessionState advanced = session.GetState();
        Assert.Equal(second.EntryId, advanced.Queue.CurrentEntryId);
        Assert.Equal(1.5, advanced.PlaybackRate);
        Assert.Equal(2, player.PrepareCalls);
        Assert.Equal(2, player.PlayCalls);
    }

    [Fact]
    public async Task Restore_under_new_admitted_epoch_is_paused_and_requires_explicit_play_before_opening()
    {
        var token = TestContext.Current.CancellationToken;
        AudioSpaceBinding oldBinding = Binding("restore");
        var oldAccess = new Access(oldBinding); var oldPlayer = new Player();
        var old = new AudioPlaybackSession(oldAccess, oldPlayer);
        AudioQueueEntry entry = Entry();
        await old.SetQueueAsync([entry], entry.EntryId, token);
        await old.PlayAsync(token);
        oldPlayer.Emit(AudioPlaybackState.Playing, TimeSpan.FromSeconds(40));
        AudioQueueSnapshot saved = old.GetState().Queue;
        await old.DisposeAsync();
        var access = new Access(Binding("restore")); var player = new Player();
        await using var restored = new AudioPlaybackSession(access, player);

        await restored.RestoreAsync(saved, token);

        Assert.Equal(AudioPlaybackState.Paused, restored.GetState().State);
        Assert.Null(restored.GetState().Position); // Restored metadata is not a new measurement.
        Assert.Equal(0, access.OpenCalls); Assert.Equal(0, player.PlayCalls); Assert.Equal(0, player.PrepareCalls);
        await restored.PlayAsync(token);
        Assert.Equal(TimeSpan.FromSeconds(40), player.LastResume);
        Assert.Equal(AudioPlaybackState.Playing, restored.GetState().State);
    }

    [Fact]
    public async Task Conditional_restore_does_not_replace_a_later_queue_revision()
    {
        var token = TestContext.Current.CancellationToken;
        AudioQueueEntry original = Entry();
        AudioQueueEntry later = Entry();
        await using var session = new AudioPlaybackSession(
            new Access(Binding("conditional-restore")),
            new Player());

        await session.SetQueueAsync(
            [original],
            original.EntryId,
            token);
        AudioQueueSnapshot snapshot = session.GetState().Queue;
        await session.SetQueueAsync([], null, token);
        long clearedRevision = session.GetState().QueueRevision;
        await session.SetQueueAsync(
            [later],
            later.EntryId,
            token);
        long laterRevision = session.GetState().QueueRevision;

        bool restored = await session.RestoreIfQueueRevisionAsync(
            snapshot,
            clearedRevision,
            token);

        AudioSessionState state = session.GetState();
        Assert.False(restored);
        Assert.Equal(laterRevision, state.QueueRevision);
        Assert.Equal(
            [later.EntryId],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(later.EntryId, state.Queue.CurrentEntryId);
    }

    [Fact]
    public async Task Remove_receipt_restores_exact_entry_without_reopening_current_source()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioSpaceBinding binding =
            Binding("remove-undo-exact");
        AudioQueueEntry first = Entry();
        AudioQueueEntry removed = Entry();
        AudioQueueEntry third = Entry();
        AudioQueueEntry fourth = Entry();
        var progress = new AudioSavedProgress(
            new AudioSourceVersion(
                removed.Asset.AssetId,
                removed.Asset.ExpectedMetadataVersion,
                new string('A', 64),
                8),
            TimeSpan.FromSeconds(9),
            TimeSpan.FromSeconds(30),
            Completed: false);
        var access = new Access(binding);
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(access, player);
        await session.RestoreAsync(
            new AudioQueueSnapshot(
                binding,
                [first, removed, third, fourth],
                first.EntryId,
                new Dictionary<Guid, AudioSavedProgress>
                {
                    [removed.EntryId] = progress
                },
                AudioRepeatMode.All,
                Shuffle: true,
                PlaybackOrder:
                    [
                        first.EntryId,
                        fourth.EntryId,
                        removed.EntryId,
                        third.EntryId
                    ],
                BlockedEntries:
                    new Dictionary<Guid, string>
                    {
                        [removed.EntryId] =
                            AudioErrorCode.RestoreUnmapped
                    }),
            token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(22));

        AudioQueueEntryRemovalResult result =
            await session.RemoveQueueEntryAsync(
                removed.EntryId,
                session.GetState().QueueRevision,
                token);

        Assert.Equal(
            AudioQueueEntryRemovalStatus.Removed,
            result.Status);
        AudioQueueEntryRemoval receipt =
            Assert.IsType<AudioQueueEntryRemoval>(
                result.Removal);
        Assert.Equal(removed, receipt.Entry);
        Assert.Equal(1, receipt.OriginalIndex);
        Assert.False(receipt.WasCurrent);
        Assert.Equal(first.EntryId, receipt.CurrentEntryIdAfterRemoval);
        Assert.Equal(
            AudioErrorCode.RestoreUnmapped,
            receipt.BlockedReason);
        Assert.Equal(2, receipt.PlaybackOrderIndexBeforeRemoval);
        Assert.Equal(
            fourth.EntryId,
            receipt.PreviousPlaybackEntryId);
        Assert.Equal(
            third.EntryId,
            receipt.NextPlaybackEntryId);
        AudioSessionState removedState = session.GetState();
        Assert.Equal(
            [first.EntryId, third.EntryId, fourth.EntryId],
            removedState.Queue.Entries.Select(
                entry => entry.EntryId));
        Assert.Equal(
            [first.EntryId, fourth.EntryId, third.EntryId],
            removedState.Queue.PlaybackOrder);
        Assert.Equal(first.EntryId, removedState.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, removedState.State);
        Assert.Equal(
            TimeSpan.FromSeconds(22),
            removedState.Position);
        Assert.DoesNotContain(
            removed.EntryId,
            removedState.Queue.Progress.Keys);
        Assert.DoesNotContain(
            removed.EntryId,
            removedState.Queue.BlockedEntries!.Keys);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
        Assert.False(Assert.Single(access.Leases).Disposed);
        Assert.True(session.CanUndoQueueEntryRemoval(receipt));

        bool restored =
            await session.UndoQueueEntryRemovalAsync(
                receipt,
                token);

        AudioSessionState restoredState = session.GetState();
        Assert.True(restored);
        Assert.Equal(
            [
                first.EntryId,
                removed.EntryId,
                third.EntryId,
                fourth.EntryId
            ],
            restoredState.Queue.Entries.Select(
                entry => entry.EntryId));
        Assert.Equal(first.EntryId, restoredState.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, restoredState.State);
        Assert.Equal(
            TimeSpan.FromSeconds(22),
            restoredState.Position);
        Assert.Equal(AudioRepeatMode.All, restoredState.Queue.RepeatMode);
        Assert.True(restoredState.Queue.Shuffle);
        Assert.Equal(
            [
                first.EntryId,
                fourth.EntryId,
                removed.EntryId,
                third.EntryId
            ],
            restoredState.Queue.PlaybackOrder);
        Assert.DoesNotContain(
            removed.EntryId,
            restoredState.Queue.Progress.Keys);
        Assert.Equal(
            AudioErrorCode.RestoreUnmapped,
            restoredState.Queue.BlockedEntries![removed.EntryId]);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
        Assert.Equal(1, player.PlayCalls);
        Assert.False(session.CanUndoQueueEntryRemoval(receipt));
    }

    [Fact]
    public async Task Remove_undo_restores_the_exact_duplicate_asset_entry()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        var asset = new AudioAssetReference(
            Guid.NewGuid(),
            expectedMetadataVersion: 7);
        AudioQueueEntry first =
            new(Guid.NewGuid(), asset);
        AudioQueueEntry second =
            new(Guid.NewGuid(), asset);
        var access = new Access(Binding("remove-duplicate"));
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(access, player);
        await session.SetQueueAsync(
            [first, second],
            first.EntryId,
            token);

        AudioQueueEntryRemovalResult result =
            await session.RemoveQueueEntryAsync(
                second.EntryId,
                session.GetState().QueueRevision,
                token);
        AudioQueueEntryRemoval receipt =
            Assert.IsType<AudioQueueEntryRemoval>(
                result.Removal);

        Assert.Equal(second, receipt.Entry);
        Assert.Equal(1, receipt.OriginalIndex);
        Assert.True(
            await session.UndoQueueEntryRemovalAsync(
                receipt,
                token));

        AudioSessionState state = session.GetState();
        Assert.Equal(
            [first.EntryId, second.EntryId],
            state.Queue.Entries.Select(
                entry => entry.EntryId));
        Assert.Equal(first, state.Queue.Entries[0]);
        Assert.Equal(second, state.Queue.Entries[1]);
        Assert.Equal(first.EntryId, state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, state.State);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public async Task Current_and_last_item_removal_undo_restores_a_legal_paused_current()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        var access = new Access(Binding("remove-current"));
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(access, player);
        await session.SetQueueAsync(
            [first, second],
            first.EntryId,
            token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(13));

        AudioQueueEntryRemovalResult currentRemoval =
            await session.RemoveQueueEntryAsync(
                first.EntryId,
                session.GetState().QueueRevision,
                token);
        AudioQueueEntryRemoval currentReceipt =
            Assert.IsType<AudioQueueEntryRemoval>(
                currentRemoval.Removal);
        Assert.True(currentReceipt.WasCurrent);

        AudioSessionState afterCurrent =
            session.GetState();
        Assert.Equal(second.EntryId, afterCurrent.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, afterCurrent.State);
        Assert.Equal(1, player.StopCalls);
        Assert.True(Assert.Single(access.Leases).Disposed);

        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(5));
        AudioSessionState beforeCurrentUndo =
            session.GetState();
        Assert.True(
            await session.UndoQueueEntryRemovalAsync(
                currentReceipt,
                token));
        AudioSessionState currentRestored =
            session.GetState();
        Assert.Equal(
            [first.EntryId, second.EntryId],
            currentRestored.Queue.Entries.Select(
                entry => entry.EntryId));
        Assert.Equal(second.EntryId, currentRestored.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, currentRestored.State);
        Assert.Equal(
            beforeCurrentUndo.QueueRevision,
            currentRestored.QueueRevision - 1);
        Assert.Equal(
            TimeSpan.FromSeconds(5),
            currentRestored.Position);
        Assert.Equal(2, access.OpenCalls);
        Assert.Equal(2, player.PrepareCalls);
        Assert.Equal(2, player.PlayCalls);

        AudioQueueEntryRemovalResult firstRemoval =
            await session.RemoveQueueEntryAsync(
                first.EntryId,
                session.GetState().QueueRevision,
                token);
        AudioQueueEntryRemoval firstReceipt =
            Assert.IsType<AudioQueueEntryRemoval>(
                firstRemoval.Removal);
        Assert.False(firstReceipt.WasCurrent);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        AudioQueueEntryRemovalResult lastRemoval =
            await session.RemoveQueueEntryAsync(
                second.EntryId,
                session.GetState().QueueRevision,
                token);
        AudioQueueEntryRemoval lastReceipt =
            Assert.IsType<AudioQueueEntryRemoval>(
                lastRemoval.Removal);
        Assert.True(lastReceipt.WasCurrent);
        Assert.Empty(session.GetState().Queue.Entries);
        Assert.Null(session.GetState().Queue.CurrentEntryId);
        Assert.Equal(
            AudioPlaybackState.Stopped,
            session.GetState().State);

        Assert.True(
            await session.UndoQueueEntryRemovalAsync(
                lastReceipt,
                token));
        AudioSessionState lastRestored =
            session.GetState();
        Assert.Equal(
            [second.EntryId],
            lastRestored.Queue.Entries.Select(
                entry => entry.EntryId));
        Assert.Equal(second.EntryId, lastRestored.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, lastRestored.State);
        Assert.False(
            session.CanUndoQueueEntryRemoval(
                firstReceipt));
        Assert.Equal(2, access.OpenCalls);
        Assert.Equal(2, player.PrepareCalls);
        Assert.Equal(2, player.PlayCalls);
    }

    [Fact]
    public async Task Removal_and_undo_reject_a_later_queue_revision()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        AudioQueueEntry later = Entry();
        await using var session =
            new AudioPlaybackSession(
                new Access(Binding("remove-stale")),
                new Player());
        await session.SetQueueAsync(
            [first, second],
            first.EntryId,
            token);
        long staleRevision =
            session.GetState().QueueRevision;
        await session.SetQueueAsync(
            [second, first],
            first.EntryId,
            token);
        AudioSessionState reordered =
            session.GetState();

        AudioQueueEntryRemovalResult staleRemoval =
            await session.RemoveQueueEntryAsync(
                second.EntryId,
                staleRevision,
                token);

        Assert.Equal(
            AudioQueueEntryRemovalStatus.Stale,
            staleRemoval.Status);
        Assert.Null(staleRemoval.Removal);
        Assert.Equal(
            [second.EntryId, first.EntryId],
            session.GetState().Queue.Entries.Select(
                entry => entry.EntryId));

        AudioQueueEntryRemovalResult removed =
            await session.RemoveQueueEntryAsync(
                second.EntryId,
                session.GetState().QueueRevision,
                token);
        AudioQueueEntryRemoval receipt =
            Assert.IsType<AudioQueueEntryRemoval>(
                removed.Removal);
        await session.SetQueueAsync(
            [later],
            later.EntryId,
            token);
        AudioSessionState laterState =
            session.GetState();

        Assert.False(
            await session.UndoQueueEntryRemovalAsync(
                receipt,
                token));
        Assert.Equal(
            [later.EntryId],
            session.GetState().Queue.Entries.Select(
                entry => entry.EntryId));
        Assert.Equal(
            laterState.QueueRevision,
            session.GetState().QueueRevision);
        Assert.Equal(
            reordered.QueueRevision + 2,
            laterState.QueueRevision);
    }

    [Fact]
    public async Task Removal_receipt_cannot_cross_a_restarted_session_with_matching_fields()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioSpaceBinding binding =
            Binding("remove-restart");
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        await using var original =
            new AudioPlaybackSession(
                new Access(binding),
                new Player());
        await original.SetQueueAsync(
            [first, second],
            first.EntryId,
            token);
        AudioQueueEntryRemovalResult originalRemoval =
            await original.RemoveQueueEntryAsync(
                second.EntryId,
                original.GetState().QueueRevision,
                token);
        AudioQueueEntryRemoval originalReceipt =
            Assert.IsType<AudioQueueEntryRemoval>(
                originalRemoval.Removal);

        await using var restarted =
            new AudioPlaybackSession(
                new Access(binding),
                new Player());
        await restarted.SetQueueAsync(
            [first, second],
            first.EntryId,
            token);
        AudioQueueEntryRemovalResult restartedRemoval =
            await restarted.RemoveQueueEntryAsync(
                second.EntryId,
                restarted.GetState().QueueRevision,
                token);
        AudioQueueEntryRemoval restartedReceipt =
            Assert.IsType<AudioQueueEntryRemoval>(
                restartedRemoval.Removal);

        Assert.Equal(
            originalReceipt.QueueRevisionAfterRemoval,
            restartedReceipt.QueueRevisionAfterRemoval);
        Assert.Equal(
            originalReceipt.WasQueueEmptyAfterRemoval,
            restartedReceipt.WasQueueEmptyAfterRemoval);
        Assert.False(
            await restarted.UndoQueueEntryRemovalAsync(
                originalReceipt,
                token));
        Assert.Equal(
            [first.EntryId],
            restarted.GetState().Queue.Entries.Select(
                entry => entry.EntryId));
        Assert.True(
            restarted.CanUndoQueueEntryRemoval(
                restartedReceipt));
    }

    [Fact]
    public async Task Rejected_remove_and_undo_keep_the_source_receipt_and_persisted_order()
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("remove-guard");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(access, player, store);
        var current = Entry();
        var other = Entry();
        await session.SetQueueAsync([current, other], current.EntryId, token);
        await session.PlayAsync(token);
        var removed = await session.RemoveQueueEntryAsync(
            other.EntryId, session.GetState().QueueRevision, token);
        var receipt = Assert.IsType<AudioQueueEntryRemoval>(removed.Removal);
        await session.FlushAsync(token);
        var saved = store.Stored;
        var rejected = await session.RemoveQueueEntryAsync(
            current.EntryId, receipt.QueueRevisionAfterRemoval, token, () => false);
        Assert.Equal(AudioQueueEntryRemovalStatus.Stale, rejected.Status);
        Assert.False(await session.UndoQueueEntryRemovalAsync(receipt, token, () => false));
        Assert.Same(saved, store.Stored);
        Assert.Equal(receipt.QueueRevisionAfterRemoval, session.GetState().QueueRevision);
        Assert.True(session.CanUndoQueueEntryRemoval(receipt));
        Assert.Equal(0, player.StopCalls);
        Assert.Equal(1, access.OpenCalls);

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            session.UndoQueueEntryRemovalAsync(receipt, cancel.Token, () =>
            {
                cancel.Cancel();
                return true;
            }));
        Assert.True(session.CanUndoQueueEntryRemoval(receipt));
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        Assert.True(await session.UndoQueueEntryRemovalAsync(receipt, token, () => true));
        Assert.Equal(0, player.StopCalls);
        await session.CloseAsync(token);
        await using var reopened = new AudioPlaybackSession(new Access(binding), new Player(), store);
        await reopened.RestoreSavedAsync(token);
        Assert.Equal([current, other], reopened.GetState().Queue.Entries);
        Assert.False(reopened.CanUndoQueueEntryRemoval(receipt));
    }

    [Fact]
    public async Task An_older_remove_request_cannot_consume_the_last_successful_undo()
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("remove-older");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player, store);
        var current = Entry();
        var other = Entry();
        await session.SetQueueAsync([current, other], current.EntryId, token);
        await session.PlayAsync(token);
        var revision = session.GetState().QueueRevision;
        var removal = await session.RemoveQueueEntryAsync(other.EntryId, revision, token);
        var receipt = Assert.IsType<AudioQueueEntryRemoval>(removal.Removal);
        Assert.True(session.CanUndoQueueEntryRemoval(receipt));
        await session.FlushAsync(token);
        var saved = store.Stored;

        var stale = await session.RemoveQueueEntryAsync(current.EntryId, revision, token);
        Assert.Equal(AudioQueueEntryRemovalStatus.Stale, stale.Status);
        Assert.Same(saved, store.Stored);
        Assert.True(session.CanUndoQueueEntryRemoval(receipt));
        Assert.True(await session.UndoQueueEntryRemovalAsync(receipt, token));
        Assert.Equal([current, other], session.GetState().Queue.Entries);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
    }

    [Fact]
    public async Task Only_the_latest_removal_is_undoable_and_one_undo_is_consumed()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        AudioQueueEntry third = Entry();
        await using var session =
            new AudioPlaybackSession(
                new Access(Binding("remove-single-layer")),
                new Player());
        await session.SetQueueAsync(
            [first, second, third],
            first.EntryId,
            token);

        AudioQueueEntryRemovalResult firstRemoval =
            await session.RemoveQueueEntryAsync(
                second.EntryId,
                session.GetState().QueueRevision,
                token);
        AudioQueueEntryRemoval firstReceipt =
            Assert.IsType<AudioQueueEntryRemoval>(
                firstRemoval.Removal);
        AudioQueueEntryRemovalResult secondRemoval =
            await session.RemoveQueueEntryAsync(
                third.EntryId,
                session.GetState().QueueRevision,
                token);
        AudioQueueEntryRemoval secondReceipt =
            Assert.IsType<AudioQueueEntryRemoval>(
                secondRemoval.Removal);

        Assert.False(
            await session.UndoQueueEntryRemovalAsync(
                firstReceipt,
                token));
        Assert.True(
            await session.UndoQueueEntryRemovalAsync(
                secondReceipt,
                token));
        Assert.False(
            await session.UndoQueueEntryRemovalAsync(
                secondReceipt,
                token));
        Assert.Equal(
            [first.EntryId, third.EntryId],
            session.GetState().Queue.Entries.Select(
                entry => entry.EntryId));
        Assert.False(
            session.CanUndoQueueEntryRemoval(
                secondReceipt));
    }

    [Fact]
    public async Task Changed_content_never_receives_an_old_saved_position()
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("changed"); var entry = Entry();
        var previous = new AudioSourceVersion(entry.Asset.AssetId, entry.Asset.ExpectedMetadataVersion, new string('A', 64), 8);
        var saved = new AudioQueueSnapshot(binding, [entry], entry.EntryId,
            new Dictionary<Guid, AudioSavedProgress> { [entry.EntryId] = new(previous, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), false) });
        var access = new Access(binding) { Sha = new string('B', 64) }; var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        await session.RestoreAsync(saved, token);
        await session.PlayAsync(token);
        Assert.Null(player.LastResume);
        Assert.Equal(new string('B', 64), session.GetState().Source!.SourceSha256);
    }

    [Fact]
    public async Task Reordering_preserves_current_entry_progress_and_lease_and_ignores_late_old_callbacks()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("order")); var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry(), second = Entry();
        await session.SetQueueAsync([first, second], first.EntryId, token);
        await session.PlayAsync(token);
        player.Emit(AudioPlaybackState.Playing, TimeSpan.FromSeconds(22));

        await session.SetQueueAsync([second, first], null, token);
        player.Emit(new(Guid.NewGuid(), AudioPlaybackState.Playing, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60)));

        Assert.Equal(first.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(TimeSpan.FromSeconds(22), session.GetState().Position);
        Assert.Equal(1, access.OpenCalls); Assert.Equal(0, player.StopCalls);
        Assert.False(Assert.Single(access.Leases).Disposed);
    }

    [Fact]
    public async Task Appending_keeps_the_playing_source_and_existing_order()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        var access = new Access(Binding("append"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        await session.SetQueueAsync([first], first.EntryId, token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(22));
        long revision = session.GetState().QueueRevision;

        int added = await session.AppendQueueEntriesAsync(
            [second],
            token);

        AudioSessionState appended = session.GetState();
        Assert.Equal(1, added);
        Assert.Equal(
            [first.EntryId, second.EntryId],
            appended.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(
            [first.EntryId, second.EntryId],
            appended.Queue.PlaybackOrder);
        Assert.Equal(first.EntryId, appended.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, appended.State);
        Assert.Equal(TimeSpan.FromSeconds(22), appended.Position);
        Assert.True(appended.QueueRevision > revision);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);

        long duplicateRevision = appended.QueueRevision;
        Assert.Equal(
            0,
            await session.AppendQueueEntriesAsync([second], token));
        Assert.Equal(
            duplicateRevision,
            session.GetState().QueueRevision);
        Assert.Equal(first.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        Assert.Equal(TimeSpan.FromSeconds(22), session.GetState().Position);
    }

    [Fact]
    public async Task Appending_beyond_capacity_rejects_the_whole_batch_without_mutation()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        var access = new Access(Binding("append-full"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry[] entries = Enumerable
            .Range(
                0,
                AudioPlaybackSession.MaximumQueueEntries - 1)
            .Select(_ => Entry())
            .ToArray();
        await session.SetQueueAsync(
            entries,
            entries[0].EntryId,
            token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(22));
        AudioSessionState before = session.GetState();

        AudioException failure =
            await Assert.ThrowsAsync<AudioException>(
                () => session.AppendQueueEntriesAsync(
                    [Entry(), Entry()],
                    token));

        AudioSessionState after = session.GetState();
        Assert.Equal(AudioErrorCode.QueueFull, failure.Code);
        Assert.Equal(
            before.QueueRevision,
            after.QueueRevision);
        Assert.Equal(
            entries.Select(entry => entry.EntryId),
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(
            before.Queue.CurrentEntryId,
            after.Queue.CurrentEntryId);
        Assert.Equal(
            AudioPlaybackState.Playing,
            after.State);
        Assert.Equal(
            TimeSpan.FromSeconds(22),
            after.Position);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
        Assert.False(Assert.Single(access.Leases).Disposed);
    }

    [Fact]
    public async Task Conditional_batch_append_reports_added_duplicate_and_empty_queue_without_autoplay()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("batch-outcome");
        var access = new Access(binding);
        var player = new Player();
        var store = new MemoryStore(binding);
        await using var session =
            new AudioPlaybackSession(access, player, store);
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        AudioQueueEntry third = Entry();

        AudioQueueAppendOutcome empty =
            (await session.AppendQueueEntriesWithOutcomeIfAsync(
                [first, second],
                () => true,
                token))!;

        AudioSessionState emptyState = session.GetState();
        Assert.Equal(2, empty.AddedCount);
        Assert.Equal(0, empty.DuplicateCount);
        Assert.True(empty.QueueWasEmpty);
        Assert.Equal(emptyState.QueueRevision, empty.QueueRevision);
        Assert.Equal(
            [first.EntryId, second.EntryId],
            emptyState.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(first.EntryId, emptyState.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, emptyState.State);
        Assert.Null(emptyState.Position);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
        Assert.Equal(2, store.Stored?.Snapshot.Entries.Count);

        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(22));
        AudioSessionState before = session.GetState();

        AudioQueueAppendOutcome partial =
            (await session.AppendQueueEntriesWithOutcomeIfAsync(
                [second, third],
                () => true,
                token))!;

        AudioSessionState after = session.GetState();
        Assert.Equal(1, partial.AddedCount);
        Assert.Equal(1, partial.DuplicateCount);
        Assert.False(partial.QueueWasEmpty);
        Assert.Equal(before.QueueRevision + 1, partial.QueueRevision);
        Assert.Equal(
            [first.EntryId, second.EntryId, third.EntryId],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(first.EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(TimeSpan.FromSeconds(22), after.Position);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
    }

    [Fact]
    public async Task Conditional_batch_append_dedupes_before_capacity_and_rejects_overflow_atomically()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("batch-capacity");
        var access = new Access(binding);
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(access, player);
        AudioQueueEntry[] existing = Enumerable
            .Range(
                0,
                AudioPlaybackSession.MaximumQueueEntries - 1)
            .Select(_ => Entry())
            .ToArray();
        await session.SetQueueAsync(
            existing,
            existing[0].EntryId,
            token);
        AudioQueueEntry fitsAtBoundary = Entry();

        AudioQueueAppendOutcome accepted =
            (await session.AppendQueueEntriesWithOutcomeIfAsync(
                [.. existing, fitsAtBoundary],
                () => true,
                token))!;

        AudioSessionState full = session.GetState();
        Assert.Equal(1, accepted.AddedCount);
        Assert.Equal(existing.Length, accepted.DuplicateCount);
        Assert.False(accepted.QueueWasEmpty);
        Assert.Equal(
            AudioPlaybackSession.MaximumQueueEntries,
            full.Queue.Entries.Count);
        Assert.Equal(
            fitsAtBoundary.EntryId,
            full.Queue.Entries[^1].EntryId);
        AudioQueueEntry overflow = Entry();
        AudioSessionState before = session.GetState();

        AudioException failure =
            await Assert.ThrowsAsync<AudioException>(
                () => session.AppendQueueEntriesWithOutcomeIfAsync(
                    [.. existing, fitsAtBoundary, overflow],
                    () => true,
                    token));

        AudioSessionState after = session.GetState();
        Assert.Equal(AudioErrorCode.QueueFull, failure.Code);
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            before.Queue.Entries.Select(entry => entry.EntryId),
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(before.Queue.CurrentEntryId, after.Queue.CurrentEntryId);
        Assert.Equal(before.State, after.State);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public async Task Conditional_batch_append_commit_point_stale_rejection_preserves_playing_state_and_command_revision()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("batch-stale-commit");
        var access = new Access(binding);
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(access, player);
        AudioQueueEntry current = Entry();
        await session.SetQueueAsync([current], current.EntryId, token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(17));
        FieldInfo revisionField = typeof(AudioPlaybackSession)
            .GetField(
                "_commandRevision",
                System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic)!;
        long revisionBefore = (long)revisionField.GetValue(session)!;
        AudioSessionState before = session.GetState();
        int checks = 0;
        bool StillCurrent() => Interlocked.Increment(ref checks) == 1;

        AudioQueueAppendOutcome? outcome =
            await session.AppendQueueEntriesWithOutcomeIfAsync(
                [Entry()],
                StillCurrent,
                token);

        AudioSessionState after = session.GetState();
        Assert.Null(outcome);
        Assert.True(checks >= 2);
        Assert.Equal(revisionBefore, (long)revisionField.GetValue(session)!);
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            [current.EntryId],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(current.EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(TimeSpan.FromSeconds(17), after.Position);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
    }

    [Fact]
    public async Task Conditional_append_rechecks_authority_after_store_wait()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("append-conditional-load");
        var store = new MemoryStore(binding);
        var loadStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLoad = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        store.LoadHook = async cancellationToken =>
        {
            loadStarted.TrySetResult();
            await releaseLoad.Task.WaitAsync(cancellationToken);
            return null;
        };
        var access = new Access(binding);
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(access, player, store);
        bool current = true;

        Task<int?> append = session.AppendQueueEntriesIfAsync(
            [Entry()],
            () => current,
            token);
        await loadStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        current = false;
        releaseLoad.TrySetResult();

        Assert.Null(await append.WaitAsync(
            TimeSpan.FromSeconds(5),
            token));
        AudioSessionState state = session.GetState();
        Assert.Empty(state.Queue.Entries);
        Assert.Null(state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Stopped, state.State);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public async Task Conditional_append_store_load_cancellation_keeps_active_playback()
    {
        CancellationToken testToken =
            TestContext.Current.CancellationToken;
        AudioSpaceBinding binding =
            Binding("append-conditional-cancel");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(access, player, store);
        AudioQueueEntry current = Entry();
        AudioQueueEntry addition = Entry();
        await session.SetQueueAsync(
            [current],
            current.EntryId,
            testToken);
        await session.PlayAsync(testToken);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(17));
        AudioSessionState before = session.GetState();
        var loadStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        store.LoadHook = async cancellationToken =>
        {
            loadStarted.TrySetResult();
            await Task.Delay(
                Timeout.InfiniteTimeSpan,
                cancellationToken);
            return null;
        };
        typeof(AudioPlaybackSession)
            .GetField(
                "_storeLoaded",
                System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(session, false);
        using var caller = new CancellationTokenSource();

        Task<int?> append = session.AppendQueueEntriesIfAsync(
            [addition],
            () => true,
            caller.Token);
        await loadStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            testToken);
        caller.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => append.WaitAsync(
                TimeSpan.FromSeconds(5),
                testToken));
        AudioSessionState after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            before.Queue.Entries.Select(entry => entry.EntryId),
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(
            before.Queue.CurrentEntryId,
            after.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
        Assert.False(Assert.Single(access.Leases).Disposed);
    }

    [Fact]
    public async Task Guarded_single_next_checks_revision_current_and_final_authority_before_any_save()
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("single-next");
        var store = new MemoryStore(binding);
        var current = Entry();
        var tail = Entry();
        var selected = Entry();
        var access = new Access(binding);
        await using var session = new AudioPlaybackSession(access, new Player(), store);
        await session.SetQueueAsync([current, tail], current.EntryId, token);
        var snapshot = session.GetState();
        long revision = snapshot.QueueRevision;
        var saved = Assert.IsType<AudioStoredSession>(store.Stored);

        Assert.Null(await session.MoveOrInsertAfterCurrentIfAsync(
            selected, revision + 1, current.EntryId, () => true, token));
        Assert.Null(await session.MoveOrInsertAfterCurrentIfAsync(
            selected, revision, tail.EntryId, () => true, token));
        int checks = 0;
        Assert.Null(await session.MoveOrInsertAfterCurrentIfAsync(
            selected, revision, current.EntryId, () => ++checks < 3, token));
        Assert.Equal(3, checks);
        foreach (var unchanged in new[] { current, tail })
        {
            Assert.Equal(AudioQueueInsertionOutcome.NoChange,
                await session.MoveOrInsertAfterCurrentIfAsync(
                    unchanged, revision, current.EntryId, () => true, token));
        }
        var invalidBatch = await session.PlaceBatchAfterCurrentIfAsync(
            [selected], revision, current.EntryId, () => true, token);
        Assert.Equal(AudioQueueBatchPlacementOutcome.Invalid, invalidBatch.Outcome);
        Assert.Equal(revision, session.GetState().QueueRevision);
        Assert.Same(saved, store.Stored);
        Assert.Equal(0, access.OpenCalls);

        Assert.Equal(AudioQueueInsertionOutcome.Inserted,
            await session.MoveOrInsertAfterCurrentIfAsync(
                selected, revision, current.EntryId, () => true, token));
        Assert.Equal(saved.Revision + 1, store.Stored!.Revision);
        Assert.Equal(revision + 1, session.GetState().QueueRevision);
        Assert.Null(await session.MoveOrInsertAfterCurrentIfAsync(
            tail, revision, current.EntryId, () => true, token));
        Assert.Equal(saved.Revision + 1, store.Stored.Revision);
        await session.CloseAsync(token);

        await using var reopened = new AudioPlaybackSession(new Access(binding), new Player(), store);
        await reopened.RestoreSavedAsync(token);
        var state = reopened.GetState();
        Assert.Equal([current, selected, tail], state.Queue.Entries);
        Assert.Equal(current.EntryId, state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, state.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Guarded_single_queue_edit_cancelled_by_final_callback_does_not_commit(bool playNext)
    {
        var token = TestContext.Current.CancellationToken;
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        var binding = Binding("cancel-single");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player, store);
        var current = Entry();
        await session.SetQueueAsync([current], current.EntryId, token);
        await session.PlayAsync(token);
        player.Emit(AudioPlaybackState.Playing, TimeSpan.FromSeconds(17));
        // Drain the real observation save before checking for writes by the cancelled command.
        await session.FlushAsync(token);
        var before = session.GetState();
        var saved = store.Stored;
        int calls = 0;
        bool StillCurrent()
        {
            if (++calls == (playNext ? 3 : 2))
                cancelled.Cancel();
            return true;
        }

        if (playNext)
        {
            Assert.Null(await session.MoveOrInsertAfterCurrentIfAsync(
                Entry(), before.QueueRevision, current.EntryId, StillCurrent, cancelled.Token));
        }
        else
        {
            Assert.Null(await session.AppendQueueEntriesIfAsync([Entry()], StillCurrent, cancelled.Token));
        }

        Assert.True(cancelled.IsCancellationRequested);
        var after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(current, Assert.Single(after.Queue.Entries));
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Same(saved, store.Stored);
        Assert.Equal(0, player.StopCalls);
        Assert.Equal(1, access.OpenCalls);
    }

    [Fact]
    public async Task Next_track_move_or_insert_preserves_current_source_and_is_idempotent()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        var access = new Access(Binding("next-insert"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry third = Entry();
        AudioQueueEntry selected = Entry();
        await session.SetQueueAsync([first, third], first.EntryId, token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(17));

        AudioQueueInsertionOutcome inserted =
            await session.MoveOrInsertAfterCurrentAsync(selected, token);

        AudioSessionState insertedState = session.GetState();
        Assert.Equal(AudioQueueInsertionOutcome.Inserted, inserted);
        Assert.Equal(
            [first.EntryId, selected.EntryId, third.EntryId],
            insertedState.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(first.EntryId, insertedState.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, insertedState.State);
        Assert.Equal(TimeSpan.FromSeconds(17), insertedState.Position);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
        long stableRevision = insertedState.QueueRevision;

        Assert.Equal(
            AudioQueueInsertionOutcome.NoChange,
            await session.MoveOrInsertAfterCurrentAsync(selected, token));
        Assert.Equal(
            AudioQueueInsertionOutcome.NoChange,
            await session.MoveOrInsertAfterCurrentAsync(first, token));
        Assert.Equal(stableRevision, session.GetState().QueueRevision);
        Assert.Equal(
            [first.EntryId, selected.EntryId, third.EntryId],
            session.GetState().Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
    }

    [Fact]
    public async Task Next_track_moves_an_existing_entry_once_for_the_current_session()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        var access = new Access(Binding("next-move"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry third = Entry();
        AudioQueueEntry selected = Entry();
        await session.SetQueueAsync(
            [first, third, selected],
            first.EntryId,
            token);
        long revision = session.GetState().QueueRevision;

        AudioQueueInsertionOutcome moved =
            await session.MoveOrInsertAfterCurrentAsync(selected, token);

        Assert.Equal(AudioQueueInsertionOutcome.Moved, moved);
        Assert.Equal(
            [first.EntryId, selected.EntryId, third.EntryId],
            session.GetState().Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(first.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.True(session.GetState().QueueRevision > revision);
        Assert.Equal(1, session.GetState().Queue.Entries
            .Count(entry => entry.EntryId == selected.EntryId));
        Assert.Equal(0, access.OpenCalls);
    }

    [Fact]
    public async Task
        Queue_boundary_move_preserves_current_source_and_noop_does_not_save()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioSpaceBinding binding =
            Binding("queue-boundary-preserve");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(
                access,
                player,
                store);
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        AudioQueueEntry current = Entry();
        AudioQueueEntry last = Entry();
        await session.SetQueueAsync(
            [first, second, current, last],
            current.EntryId,
            token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(23));
        AudioSessionState before = session.GetState();
        long saveRevisionBefore =
            store.Stored?.Revision ?? 0;
        int openCallsBefore = access.OpenCalls;
        int prepareCallsBefore = player.PrepareCalls;
        int playCallsBefore = player.PlayCalls;
        int stopCallsBefore = player.StopCalls;

        AudioQueueBoundaryMoveResult moved =
            await session.MoveQueueEntryToBoundaryAsync(
                last.EntryId,
                AudioQueueBoundary.Start,
                before.QueueRevision,
                token);

        AudioSessionState after = session.GetState();
        Assert.Equal(
            AudioQueueBoundaryMoveStatus.Moved,
            moved.Status);
        Assert.Equal(3, moved.OriginalIndex);
        Assert.Equal(0, moved.ResultIndex);
        Assert.Equal(
            [
                last.EntryId,
                first.EntryId,
                second.EntryId,
                current.EntryId
            ],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(current.EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(TimeSpan.FromSeconds(23), after.Position);
        Assert.Equal(before.Source, after.Source);
        Assert.True(after.QueueRevision > before.QueueRevision);
        Assert.Equal(openCallsBefore, access.OpenCalls);
        Assert.Equal(prepareCallsBefore, player.PrepareCalls);
        Assert.Equal(playCallsBefore, player.PlayCalls);
        Assert.Equal(stopCallsBefore, player.StopCalls);
        Assert.True((store.Stored?.Revision ?? 0)
            > saveRevisionBefore);

        long stableRevision = after.QueueRevision;
        long stableStoredRevision =
            store.Stored?.Revision ?? 0;
        AudioQueueBoundaryMoveResult noChange =
            await session.MoveQueueEntryToBoundaryAsync(
                last.EntryId,
                AudioQueueBoundary.Start,
                stableRevision,
                token);

        Assert.Equal(
            AudioQueueBoundaryMoveStatus.NoChange,
            noChange.Status);
        Assert.Equal(
            stableRevision,
            session.GetState().QueueRevision);
        Assert.Equal(
            stableStoredRevision,
            store.Stored?.Revision ?? 0);
        Assert.Equal(openCallsBefore, access.OpenCalls);
        Assert.Equal(stopCallsBefore, player.StopCalls);
    }

    [Fact]
    public async Task
        Queue_boundary_move_rejects_an_older_revision_after_an_interleaved_append()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioSpaceBinding binding =
            Binding("queue-boundary-cas");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(
                access,
                player,
                store);
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        AudioQueueEntry third = Entry();
        AudioQueueEntry inserted = Entry();
        await session.SetQueueAsync(
            [first, second, third],
            first.EntryId,
            token);
        long observedRevision =
            session.GetState().QueueRevision;
        var saveStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSave = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int saveCalls = 0;
        store.SaveHook = async (
            expectedRevision,
            snapshot,
            cancellationToken) =>
        {
            if (Interlocked.Increment(ref saveCalls) == 1)
            {
                saveStarted.TrySetResult();
                await releaseSave.Task.WaitAsync(
                    cancellationToken);
            }
            long actual = store.Stored?.Revision ?? 0;
            if (actual != expectedRevision)
            {
                return new(
                    AudioStateSaveStatus.VersionConflict,
                    actual);
            }
            store.Stored =
                new(actual + 1, snapshot);
            return new(
                AudioStateSaveStatus.Saved,
                actual + 1);
        };

        Task<int> append =
            session.AppendQueueEntriesAsync(
                [inserted],
                token);
        await saveStarted.Task.WaitAsync(token);
        Task<AudioQueueBoundaryMoveResult> move =
            session.MoveQueueEntryToBoundaryAsync(
                third.EntryId,
                AudioQueueBoundary.Start,
                observedRevision,
                token);
        Assert.False(move.IsCompleted);
        releaseSave.TrySetResult();
        await append.WaitAsync(token);
        AudioQueueBoundaryMoveResult result =
            await move.WaitAsync(token);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            AudioQueueBoundaryMoveStatus.Stale,
            result.Status);
        Assert.Equal(
            [
                first.EntryId,
                second.EntryId,
                third.EntryId,
                inserted.EntryId
            ],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(first.EntryId, state.Queue.CurrentEntryId);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Queue_step_only_moves_one_neighbor_and_restores_exact_order(bool up)
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("step-persistence");
        var store = new MemoryStore(binding);
        var first = Entry();
        var current = Entry();
        var last = Entry();
        var opening = new AudioPlaybackSession(new Access(binding), new Player(), store);
        await opening.SetQueueAsync([first, current, last], current.EntryId, token);
        await opening.SetPlaybackOptionsAsync(AudioRepeatMode.All, true, token);
        var before = opening.GetState();
        var edge = up ? AudioQueueBoundary.Start : AudioQueueBoundary.End;
        var target = up ? last : first;
        AudioQueueEntry[] expected = up ? [first, last, current] : [current, first, last];

        var moved = await opening.MoveQueueEntryTowardsBoundaryAsync(
            target.EntryId, edge, singleStep: true, before.QueueRevision, () => true, token);

        var after = opening.GetState();
        Assert.Equal(AudioQueueBoundaryMoveStatus.Moved, moved.Status);
        Assert.Equal(1, moved.ResultIndex);
        Assert.Equal(before.QueueRevision + 1, after.QueueRevision);
        Assert.Equal(expected, after.Queue.Entries);
        Assert.Equal(current.EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(before.Queue.PlaybackOrder, after.Queue.PlaybackOrder);
        await opening.CloseAsync(token);

        var access = new Access(binding);
        var player = new Player();
        await using var restored = new AudioPlaybackSession(access, player, store);
        await restored.RestoreSavedAsync(token);
        var state = restored.GetState();
        Assert.Equal(expected, state.Queue.Entries);
        Assert.Equal(before.Queue.PlaybackOrder, state.Queue.PlaybackOrder);
        Assert.True(state.Queue.Shuffle);
        Assert.Equal(current.EntryId, state.Queue.CurrentEntryId);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public async Task Queue_boundary_move_persists_and_restores_the_exact_entry_order()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioSpaceBinding binding =
            Binding("queue-boundary-persist");
        var store = new MemoryStore(binding);
        AudioQueueEntry first = Entry();
        AudioQueueEntry current = Entry();
        AudioQueueEntry last = Entry();
        var opening = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            store);
        await opening.SetQueueAsync(
            [first, current, last],
            current.EntryId,
            token);
        long revision = opening.GetState().QueueRevision;

        AudioQueueBoundaryMoveResult moved =
            await opening.MoveQueueEntryToBoundaryAsync(
                last.EntryId,
                AudioQueueBoundary.Start,
                revision,
                token);

        Assert.Equal(
            AudioQueueBoundaryMoveStatus.Moved,
            moved.Status);
        await opening.FlushAsync(token);
        await opening.CloseAsync(token);

        var access = new Access(binding);
        var player = new Player();
        await using var restored =
            new AudioPlaybackSession(access, player, store);
        await restored.RestoreSavedAsync(token);

        AudioSessionState state = restored.GetState();
        Assert.Equal(
            [last.EntryId, first.EntryId, current.EntryId],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(
            [last.EntryId, first.EntryId, current.EntryId],
            state.Queue.PlaybackOrder);
        Assert.Equal(current.EntryId, state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, state.State);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public async Task
        Queue_boundary_move_uses_entry_identity_at_capacity_with_repeated_assets()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioQueueEntry[] entries = Enumerable.Range(0, 512)
            .Select(_ => Entry())
            .ToArray();
        Guid repeatedAssetId =
            entries[0].Asset.AssetId;
        entries[^1] = new AudioQueueEntry(
            entries[^1].EntryId,
            new AudioAssetReference(
                repeatedAssetId,
                entries[0].Asset.ExpectedMetadataVersion));
        Guid currentEntryId =
            entries[256].EntryId;
        await using var session =
            new AudioPlaybackSession(
                new Access(Binding("queue-boundary-capacity")),
                new Player());
        await session.SetQueueAsync(
            entries,
            currentEntryId,
            token);
        long revision = session.GetState().QueueRevision;

        AudioQueueBoundaryMoveResult moved =
            await session.MoveQueueEntryToBoundaryAsync(
                entries[^1].EntryId,
                AudioQueueBoundary.Start,
                revision,
                token);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            AudioQueueBoundaryMoveStatus.Moved,
            moved.Status);
        Assert.Equal(512, state.Queue.Entries.Count);
        Assert.Equal(
            entries[^1].EntryId,
            state.Queue.Entries[0].EntryId);
        Assert.Equal(
            entries[0].EntryId,
            state.Queue.Entries[1].EntryId);
        Assert.Equal(
            repeatedAssetId,
            state.Queue.Entries[0].Asset.AssetId);
        Assert.Equal(
            repeatedAssetId,
            state.Queue.Entries[1].Asset.AssetId);
        Assert.NotEqual(
            state.Queue.Entries[0].EntryId,
            state.Queue.Entries[1].EntryId);
        Assert.Equal(
            currentEntryId,
            state.Queue.CurrentEntryId);
    }

    [Fact]
    public async Task Next_track_reports_ambiguous_when_the_selected_asset_has_multiple_queue_entries()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        var access = new Access(Binding("next-ambiguous"));
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(access, player);
        AudioQueueEntry current = Entry();
        Guid repeatedAssetId = Guid.NewGuid();
        AudioQueueEntry firstOccurrence = new(
            Guid.NewGuid(),
            new AudioAssetReference(repeatedAssetId, 3));
        AudioQueueEntry secondOccurrence = new(
            Guid.NewGuid(),
            new AudioAssetReference(repeatedAssetId, 3));
        await session.SetQueueAsync(
            [current, firstOccurrence, secondOccurrence],
            current.EntryId,
            token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(19));
        long revision = session.GetState().QueueRevision;

        AudioQueueInsertionOutcome outcome =
            await session.MoveOrInsertAfterCurrentAsync(
                new(
                    Guid.NewGuid(),
                    new AudioAssetReference(repeatedAssetId, 3)),
                token);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            AudioQueueInsertionOutcome.Ambiguous,
            outcome);
        Assert.Equal(revision, state.QueueRevision);
        Assert.Equal(
            [
                current.EntryId,
                firstOccurrence.EntryId,
                secondOccurrence.EntryId
            ],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(current.EntryId, state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, state.State);
        Assert.Equal(TimeSpan.FromSeconds(19), state.Position);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
    }

    [Fact]
    public async Task Repeat_all_tail_current_moves_a_wrapped_track_after_the_current_entry()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        var access = new Access(Binding("next-repeat-all"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry wrapped = Entry();
        AudioQueueEntry middle = Entry();
        AudioQueueEntry current = Entry();
        await session.SetQueueAsync(
            [wrapped, middle, current],
            current.EntryId,
            token);
        await session.SetPlaybackOptionsAsync(
            AudioRepeatMode.All,
            shuffle: false,
            token);
        long revision = session.GetState().QueueRevision;

        AudioQueueInsertionOutcome outcome =
            await session.MoveOrInsertAfterCurrentAsync(wrapped, token);

        Assert.Equal(AudioQueueInsertionOutcome.Moved, outcome);
        Assert.Equal(
            [middle.EntryId, current.EntryId, wrapped.EntryId],
            session.GetState().Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(current.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(
            [middle.EntryId, current.EntryId, wrapped.EntryId],
            session.GetState().Queue.PlaybackOrder);
        Assert.True(session.GetState().QueueRevision > revision);

        long stableRevision = session.GetState().QueueRevision;
        Assert.Equal(
            AudioQueueInsertionOutcome.NoChange,
            await session.MoveOrInsertAfterCurrentAsync(wrapped, token));
        Assert.Equal(stableRevision, session.GetState().QueueRevision);
    }

    [Fact]
    public async Task Next_track_is_conservatively_unavailable_in_shuffle_and_single_repeat()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        var access = new Access(Binding("next-modes"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        AudioQueueEntry selected = Entry();
        await session.SetQueueAsync([first, second], first.EntryId, token);

        await session.SetPlaybackOptionsAsync(
            AudioRepeatMode.Off,
            shuffle: true,
            token);
        long shuffleRevision = session.GetState().QueueRevision;
        Assert.Equal(
            AudioQueueInsertionOutcome.Unavailable,
            await session.MoveOrInsertAfterCurrentAsync(selected, token));
        Assert.Equal(shuffleRevision, session.GetState().QueueRevision);

        await session.SetPlaybackOptionsAsync(
            AudioRepeatMode.One,
            shuffle: false,
            token);
        long oneRevision = session.GetState().QueueRevision;
        Assert.Equal(
            AudioQueueInsertionOutcome.Unavailable,
            await session.MoveOrInsertAfterCurrentAsync(selected, token));
        Assert.Equal(oneRevision, session.GetState().QueueRevision);
        Assert.Equal(2, session.GetState().Queue.Entries.Count);
        Assert.Equal(0, access.OpenCalls);
    }

    [Fact]
    public async Task Next_track_insertion_is_persisted_and_restored_with_the_queue()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("next-persist");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var first = Entry();
        var third = Entry();
        var selected = Entry();
        var old = new AudioPlaybackSession(access, new Player(), store);
        await old.SetQueueAsync([first, third], first.EntryId, token);
        Assert.Equal(
            AudioQueueInsertionOutcome.Inserted,
            await old.MoveOrInsertAfterCurrentAsync(selected, token));
        await old.FlushAsync(token);
        await old.CloseAsync(token);

        var restored = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            store);
        await using (restored)
        {
            await restored.RestoreSavedAsync(token);
            AudioSessionState state = restored.GetState();
            Assert.Equal(
                [first.EntryId, selected.EntryId, third.EntryId],
                state.Queue.Entries.Select(entry => entry.EntryId));
            Assert.Equal(first.EntryId, state.Queue.CurrentEntryId);
            Assert.Equal(AudioPlaybackState.Paused, state.State);
        }
    }

    [Fact]
    public async Task Next_track_insertion_rejects_a_full_queue_without_mutation()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        var access = new Access(Binding("next-full"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry[] entries = Enumerable
            .Range(0, AudioPlaybackSession.MaximumQueueEntries)
            .Select(_ => Entry())
            .ToArray();
        await session.SetQueueAsync(entries, entries[0].EntryId, token);
        long revision = session.GetState().QueueRevision;

        AudioException failure =
            await Assert.ThrowsAsync<AudioException>(
                () => session.MoveOrInsertAfterCurrentAsync(
                    Entry(),
                    token));

        Assert.Equal(AudioErrorCode.QueueFull, failure.Code);
        Assert.Equal(revision, session.GetState().QueueRevision);
        Assert.Equal(
            entries.Select(entry => entry.EntryId),
            session.GetState().Queue.Entries.Select(entry => entry.EntryId));
    }

    [Theory]
    [InlineData(AudioPlaybackState.CodecUnknown)]
    [InlineData(AudioPlaybackState.Unsupported)]
    public async Task Unknown_or_unsupported_codec_never_calls_play_or_fakes_progress(AudioPlaybackState state)
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("codec")); var player = new Player { PrepareState = state };
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry entry = Entry();
        await session.SetQueueAsync([entry], entry.EntryId, token);
        await session.PlayAsync(token);

        Assert.Equal(state, session.GetState().State);
        Assert.Null(session.GetState().Position); Assert.Null(session.GetState().Duration);
        Assert.Equal(0, player.PlayCalls);
        Assert.True(Assert.Single(access.Leases).Disposed);
    }

    [Fact]
    public async Task A_play_request_is_not_reported_as_playing_until_the_adapter_reports_it()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("buffer")); var player = new Player { PlayState = AudioPlaybackState.Buffering };
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry entry = Entry();
        await session.SetQueueAsync([entry], null, token);
        await session.PlayAsync(token);
        Assert.Equal(AudioPlaybackState.Buffering, session.GetState().State);
        player.Emit(AudioPlaybackState.Playing, TimeSpan.FromSeconds(2));
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        Assert.Equal(TimeSpan.FromSeconds(2), session.GetState().Position);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Library_play_cannot_start_a_queue_replaced_while_saving_even_with_the_same_current_id(
        bool sameCurrent)
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("library-play-next-queue");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player, store);
        var target = Entry();
        var later = Entry();
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.SaveHook = async (revision, snapshot, ct) =>
        {
            saving.TrySetResult();
            await release.Task.WaitAsync(ct);
            store.SaveHook = null;
            return await store.SaveAsync(revision, snapshot, ct);
        };

        Task<bool> request = session.SetQueueAndPlayIfCurrentAsync(
            [target], target.EntryId, () => true, token);
        await saving.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        var nextCurrent = sameCurrent ? target : later;
        Task replace;
        try
        {
            replace = session.SetQueueAsync([target, later], nextCurrent.EntryId, token);
            Assert.False(replace.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }
        await replace.WaitAsync(token);
        Assert.False(await request.WaitAsync(token));
        var state = session.GetState();
        Assert.Equal([target, later], state.Queue.Entries);
        Assert.Equal(nextCurrent.EntryId, state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, state.State);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PlayCalls);

        Assert.True(await session.SetQueueAndPlayIfCurrentAsync(
            [later], later.EntryId, () => true, token));
        Assert.Equal(later.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
    }

    [Fact]
    public async Task Library_play_rejected_at_install_does_not_stop_or_save_the_active_source()
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("library-play-stale");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player, store);
        var original = Entry();
        var target = Entry();
        await session.SetQueueAsync([original], original.EntryId, token);
        await session.PlayAsync(token);
        await session.FlushAsync(token);
        var before = session.GetState();
        var saved = store.Stored;
        int checks = 0;
        Assert.False(await session.SetQueueAndPlayIfCurrentAsync(
            [target], target.EntryId, () => ++checks == 1, token));

        var state = session.GetState();
        Assert.Equal(before.QueueRevision, state.QueueRevision);
        Assert.Equal(original, Assert.Single(state.Queue.Entries));
        Assert.Equal(AudioPlaybackState.Playing, state.State);
        Assert.Same(saved, store.Stored);
        Assert.Equal(0, player.StopCalls);
        Assert.Equal(1, access.OpenCalls);
    }

    [Fact]
    public Task Rejected_clear_keeps_the_queued_natural_advance() =>
        VerifyRejectedQueueEditAsync(move: false);

    [Fact]
    public Task Rejected_queue_move_keeps_the_queued_natural_advance() =>
        VerifyRejectedQueueEditAsync(move: true);

    private static async Task VerifyRejectedQueueEditAsync(bool move)
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("clear-ended");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player, store);
        var first = Entry();
        var second = Entry();
        await session.SetQueueAsync([first, second], first.EntryId, token);
        await session.PlayAsync(token);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var advanced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.SaveHook = async (revision, snapshot, ct) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            store.SaveHook = null;
            return await store.SaveAsync(revision, snapshot, ct);
        };
        session.StateChanged += () =>
        {
            var state = session.GetState();
            if (state.Queue.CurrentEntryId == second.EntryId && state.State == AudioPlaybackState.Playing)
                advanced.TrySetResult();
        };

        Task flush = session.FlushAsync(token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Task? clear = null;
        Task<AudioQueueBoundaryMoveResult>? step = null;
        try
        {
            if (move)
            {
                step = session.MoveQueueEntryTowardsBoundaryAsync(
                    second.EntryId, AudioQueueBoundary.Start, singleStep: true,
                    session.GetState().QueueRevision, () => false, token);
                Assert.False(step.IsCompleted);
            }
            else
            {
                clear = session.SetQueueAsync([], null, token, canCommit: () => false);
                Assert.False(clear.IsCompleted);
            }
            player.Emit(AudioPlaybackState.Ended, TimeSpan.FromSeconds(60));
        }
        finally
        {
            release.TrySetResult();
        }
        await flush.WaitAsync(token);
        if (step is not null)
            Assert.Equal(AudioQueueBoundaryMoveStatus.Stale, (await step).Status);
        else
        {
            var rejected = await Assert.ThrowsAsync<AudioException>(() => clear!);
            Assert.Equal(AudioErrorCode.QueueInvalid, rejected.Code);
        }
        await advanced.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal([first, second], session.GetState().Queue.Entries);
        Assert.Equal(2, access.OpenCalls);
        Assert.Equal(1, player.StopCalls);
    }

    [Fact]
    public async Task Conditional_clear_cancelled_before_release_keeps_the_source_and_saved_queue()
    {
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var binding = Binding("clear-cancel");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player, store);
        var current = Entry();
        await session.SetQueueAsync([current], current.EntryId, token);
        await session.PlayAsync(token);
        await session.FlushAsync(token);
        var before = session.GetState();
        var stored = store.Stored;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            session.SetQueueAsync([], null, cancellation.Token, () =>
            {
                cancellation.Cancel();
                return true;
            }));

        var after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(current, Assert.Single(after.Queue.Entries));
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(0, player.StopCalls);
        Assert.False(Assert.Single(access.Leases).Disposed);
        Assert.Same(stored, store.Stored);
    }

    [Fact]
    public async Task Real_end_observation_advances_queue_and_releases_previous_source()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("next")); var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry(), next = Entry();
        await session.SetQueueAsync([first, next], null, token);
        await session.PlayAsync(token);
        player.Emit(AudioPlaybackState.Ended, TimeSpan.FromSeconds(60));

        Assert.Equal(next.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(2, access.OpenCalls);
        Assert.True(access.Leases[0].Disposed);
        Assert.False(access.Leases[1].Disposed);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
    }

    [Fact]
    public async Task Natural_end_then_queue_reselection_rebinds_same_content_and_restarts_completed_track()
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("queue-rebind-completed");
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry next = Entry();
        string sourceSha = new('A', 64);
        access.VersionFactory = (asset, visit) => new(
            asset.AssetId,
            asset.AssetId == first.Asset.AssetId && visit >= 3
                ? first.Asset.ExpectedMetadataVersion + 1
                : first.Asset.ExpectedMetadataVersion,
            sourceSha,
            8);

        await session.SetQueueAsync([first, next], null, token);
        await session.PlayAsync(token);
        player.Emit(AudioPlaybackState.Ended, TimeSpan.FromSeconds(60));
        Assert.Equal(next.EntryId, session.GetState().Queue.CurrentEntryId);

        await session.SelectAsync(first.EntryId, play: true, token);

        AudioSessionState state = session.GetState();
        Assert.Equal(first.EntryId, state.Queue.CurrentEntryId);
        Assert.Equal(new[] { first.EntryId, next.EntryId },
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(first.Asset.ExpectedMetadataVersion + 1,
            state.Queue.Entries[0].Asset.ExpectedMetadataVersion);
        Assert.Equal(sourceSha, state.Queue.Progress[first.EntryId].Source.SourceSha256);
        Assert.Null(player.LastResume);
        Assert.Equal(TimeSpan.Zero, state.Position);
        Assert.False(state.Queue.Progress[first.EntryId].Completed);
        Assert.Equal(AudioPlaybackState.Playing, state.State);
    }

    [Fact]
    public async Task Metadata_version_rebind_preserves_unfinished_position_after_queue_switch()
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("queue-rebind-unfinished");
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry next = Entry();
        string sourceSha = new('A', 64);
        access.VersionFactory = (asset, visit) => new(
            asset.AssetId,
            asset.AssetId == first.Asset.AssetId && visit >= 3
                ? first.Asset.ExpectedMetadataVersion + 1
                : first.Asset.ExpectedMetadataVersion,
            sourceSha,
            8);

        await session.SetQueueAsync([first, next], null, token);
        await session.PlayAsync(token);
        player.Emit(AudioPlaybackState.Playing, TimeSpan.FromSeconds(3));
        await session.SelectAsync(next.EntryId, play: true, token);
        await session.SelectAsync(first.EntryId, play: true, token);

        Assert.Equal(first.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(TimeSpan.FromSeconds(3), player.LastResume);
        Assert.False(session.GetState().Queue.Progress[first.EntryId].Completed);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
    }

    [Fact]
    public async Task Metadata_version_rebind_keeps_unfinished_position_when_prepare_fails()
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("queue-rebind-prepare-retry");
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry next = Entry();
        string sourceSha = new('A', 64);
        access.VersionFactory = (asset, visit) => new(
            asset.AssetId,
            asset.AssetId == first.Asset.AssetId
                ? visit >= 5
                    ? first.Asset.ExpectedMetadataVersion + 2
                    : visit >= 3
                        ? first.Asset.ExpectedMetadataVersion + 1
                        : first.Asset.ExpectedMetadataVersion
                : asset.ExpectedMetadataVersion,
            sourceSha,
            8);
        int prepareCalls = 0;
        player.PrepareHook = (playbackId, _) =>
        {
            prepareCalls++;
            if (prepareCalls == 3)
                throw new IOException("transient prepare failure");
            return Task.FromResult(new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Paused,
                Position: null,
                Duration: TimeSpan.FromSeconds(60)));
        };

        await session.SetQueueAsync([first, next], null, token);
        await session.PlayAsync(token);
        player.Emit(AudioPlaybackState.Playing, TimeSpan.FromSeconds(3));
        await session.SelectAsync(next.EntryId, play: true, token);
        await Assert.ThrowsAsync<IOException>(
            () => session.SelectAsync(first.EntryId, play: true, token));

        AudioSessionState afterFailure = session.GetState();
        AudioSavedProgress retained =
            afterFailure.Queue.Progress[first.EntryId];
        Assert.Equal(first.EntryId, afterFailure.Queue.CurrentEntryId);
        Assert.Equal(
            first.Asset.ExpectedMetadataVersion + 1,
            afterFailure.Queue.Entries[0].Asset.ExpectedMetadataVersion);
        Assert.Equal(
            first.Asset.ExpectedMetadataVersion + 1,
            retained.Source.MetadataVersion);
        Assert.Equal(TimeSpan.FromSeconds(3), retained.Position);
        Assert.False(retained.Completed);

        await session.SelectAsync(first.EntryId, play: true, token);

        Assert.Equal(
            first.Asset.ExpectedMetadataVersion + 2,
            session.GetState().Queue.Entries[0].Asset.ExpectedMetadataVersion);
        Assert.Equal(
            first.Asset.ExpectedMetadataVersion + 2,
            session.GetState().Queue.Progress[first.EntryId].Source.MetadataVersion);
        Assert.Equal(TimeSpan.FromSeconds(3), player.LastResume);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
    }

    [Fact]
    public async Task Metadata_version_rebind_rejects_changed_content()
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("queue-rebind-changed");
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry next = Entry();
        access.VersionFactory = (asset, visit) => new(
            asset.AssetId,
            asset.AssetId == first.Asset.AssetId && visit >= 3
                ? first.Asset.ExpectedMetadataVersion + 1
                : first.Asset.ExpectedMetadataVersion,
            asset.AssetId == first.Asset.AssetId && visit >= 3
                ? new string('B', 64)
                : new string('A', 64),
            8);

        await session.SetQueueAsync([first, next], null, token);
        await session.PlayAsync(token);
        player.Emit(AudioPlaybackState.Playing, TimeSpan.FromSeconds(3));
        await session.SelectAsync(next.EntryId, play: true, token);

        AudioException failure = await Assert.ThrowsAsync<AudioException>(
            () => session.SelectAsync(first.EntryId, play: true, token));

        Assert.Equal(AudioErrorCode.SourceChanged, failure.Code);
        Assert.Equal(first.Asset.ExpectedMetadataVersion,
            session.GetState().Queue.Entries[0].Asset.ExpectedMetadataVersion);
    }

    [Fact]
    public async Task Metadata_version_change_without_prior_content_proof_is_rejected()
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("queue-rebind-no-proof");
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry entry = Entry();
        access.VersionFactory = (asset, visit) => new(
            asset.AssetId,
            asset.ExpectedMetadataVersion + visit,
            new string('A', 64),
            8);
        await session.SetQueueAsync([entry], null, token);

        AudioException failure = await Assert.ThrowsAsync<AudioException>(
            () => session.PlayAsync(token));

        Assert.Equal(AudioErrorCode.SourceChanged, failure.Code);
        Assert.Equal(0, access.RebindCalls);
        Assert.Equal(
            entry.Asset.ExpectedMetadataVersion,
            session.GetState().Queue.Entries[0].Asset.ExpectedMetadataVersion);
    }

    [Fact]
    public async Task Cancel_during_preparation_stops_before_disposing_the_owned_stream()
    {
        var token = TestContext.Current.CancellationToken;
        var events = new List<string>();
        var access = new Access(Binding("cancel"), events); var player = new Player(events);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.PrepareHook = async (id, ct) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new(id, AudioPlaybackState.Paused);
        };
        await using var session = new AudioPlaybackSession(access, player);
        await session.SetQueueAsync([Entry()], null, token);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task play = session.PlayAsync(cancel.Token);
        await entered.Task.WaitAsync(token);
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => play);
        Assert.True(Assert.Single(access.Leases).Disposed);
        Assert.Contains("stop", events); Assert.Contains("source.dispose", events);
        Assert.True(events.IndexOf("stop") < events.IndexOf("source.dispose"));
        Assert.NotEqual(AudioPlaybackState.Playing, session.GetState().State);
    }

    [Fact]
    public async Task Stop_failure_retains_exact_source_and_primary_until_explicit_close_retry()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("failure")); var player = new Player();
        var session = new AudioPlaybackSession(access, player);
        await session.SetQueueAsync([Entry()], null, token);
        await session.PlayAsync(token);
        var primary = new IOException("fixture.stop_unconfirmed");
        player.StopFailure = primary;

        Assert.Same(primary, await Assert.ThrowsAsync<IOException>(() => session.CloseAsync(token)));
        Assert.False(Assert.Single(access.Leases).Disposed);
        Assert.False(session.GetState().IsClosed);
        Assert.Equal(AudioPlaybackState.ReleaseUnknown, session.GetState().State);
        Assert.Equal(AudioErrorCode.Closed, (await Assert.ThrowsAsync<AudioException>(() => session.PlayAsync(token))).Code);
        player.StopFailure = null;
        await session.CloseAsync(token);
        Assert.True(Assert.Single(access.Leases).Disposed);
        Assert.True(session.GetState().IsClosed); Assert.True(player.Disposed);
    }

    [Fact]
    public async Task Invalid_selection_or_unknown_seek_does_not_drop_the_current_owned_playback()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("invalid")); var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry entry = Entry();
        await session.SetQueueAsync([entry], null, token);
        await session.PlayAsync(token);

        Assert.Equal(AudioErrorCode.QueueInvalid,
            (await Assert.ThrowsAsync<AudioException>(() => session.SelectAsync(Guid.NewGuid(), false, token))).Code);
        Assert.Equal(AudioErrorCode.ProgressUnknown,
            (await Assert.ThrowsAsync<AudioException>(() => session.SeekAsync(TimeSpan.FromMinutes(2), token))).Code);

        Assert.Equal(entry.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        Assert.False(Assert.Single(access.Leases).Disposed);
        Assert.Equal(0, player.StopCalls);
    }

    [Fact]
    public async Task Current_ticket_relative_seek_uses_latest_position_once_without_transport_changes()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("relative-seek"));
        var player = new Player();
        TimeSpan? requested = null;
        player.SeekHook = (playbackId, position, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            requested = position;
            return Task.FromResult(new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Playing,
                TimeSpan.FromSeconds(10.95),
                TimeSpan.FromSeconds(60)));
        };
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry entry = Entry();
        await session.SetQueueAsync([entry], entry.EntryId, token);
        await session.PlayAsync(token);
        player.Emit(AudioPlaybackState.Playing, TimeSpan.FromSeconds(20));
        long queueRevision = session.GetState().QueueRevision;
        AudioTransportTicket ticket =
            Assert.IsType<AudioTransportTicket>(
                session.TryCreateTransportTicket());
        player.Emit(AudioPlaybackState.Playing, TimeSpan.FromSeconds(21));

        AudioTransportCommandResult result =
            await session.SeekRelativeAsync(
                ticket,
                -AudioRelativeSeekPolicy.Interval,
                token);

        Assert.Equal(AudioTransportCommandStatus.Applied, result.Status);
        Assert.Equal(TimeSpan.FromSeconds(11), requested);
        Assert.Equal(TimeSpan.FromSeconds(10.95), result.State.Position);
        Assert.Equal(
            TimeSpan.FromSeconds(10.95),
            result.State.Queue.Progress[entry.EntryId].Position);
        Assert.Equal(AudioPlaybackState.Playing, result.State.State);
        Assert.Equal(queueRevision, result.State.QueueRevision);
        Assert.Equal(entry.EntryId, result.State.Queue.CurrentEntryId);
        Assert.Equal(1, player.SeekCalls);
        Assert.Equal(1, player.PlayCalls);
        Assert.Equal(0, player.StopCalls);
        Assert.False(Assert.Single(access.Leases).Disposed);
    }

    [Fact]
    public async Task Paused_relative_seek_remains_paused_and_keeps_the_source()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("relative-paused"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry entry = Entry();
        await session.SetQueueAsync([entry], entry.EntryId, token);
        await session.PlayAsync(token);
        await session.PauseAsync(token);
        player.Emit(AudioPlaybackState.Paused, TimeSpan.FromSeconds(7));
        AudioTransportTicket ticket =
            Assert.IsType<AudioTransportTicket>(
                session.TryCreateTransportTicket());

        AudioTransportCommandResult result =
            await session.SeekRelativeAsync(
                ticket,
                AudioRelativeSeekPolicy.Interval,
                token);

        Assert.Equal(AudioTransportCommandStatus.Applied, result.Status);
        Assert.Equal(TimeSpan.FromSeconds(17), result.State.Position);
        Assert.Equal(AudioPlaybackState.Paused, result.State.State);
        Assert.Equal(0, player.StopCalls);
        Assert.False(Assert.Single(access.Leases).Disposed);
    }

    [Fact]
    public async Task Reselecting_the_same_entry_makes_an_older_relative_ticket_stale()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("relative-reselect"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        await session.SetQueueAsync(
            [first, second],
            first.EntryId,
            token);
        await session.PlayAsync(token);
        player.Emit(AudioPlaybackState.Playing, TimeSpan.FromSeconds(21));
        AudioTransportTicket stale =
            Assert.IsType<AudioTransportTicket>(
                session.TryCreateTransportTicket());

        await session.SelectAsync(second.EntryId, false, token);
        await session.SelectAsync(first.EntryId, false, token);
        int seeksBefore = player.SeekCalls;

        AudioTransportCommandResult result =
            await session.SeekRelativeAsync(
                stale,
                -AudioRelativeSeekPolicy.Interval,
                token);

        Assert.Equal(AudioTransportCommandStatus.StaleTarget, result.Status);
        Assert.Equal(seeksBefore, player.SeekCalls);
        Assert.Equal(first.EntryId, result.State.Queue.CurrentEntryId);
        Assert.False(session.GetState().IsClosing);
    }

    [Fact]
    public async Task Forward_boundary_no_change_does_not_cancel_queued_auto_advance()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("relative-boundary"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        await session.SetQueueAsync(
            [first, second],
            first.EntryId,
            token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(50));
        AudioTransportTicket ticket =
            Assert.IsType<AudioTransportTicket>(
                session.TryCreateTransportTicket());
        int seeksBefore = player.SeekCalls;

        AudioTransportCommandResult noChange =
            await session.SeekRelativeAsync(
                ticket,
                AudioRelativeSeekPolicy.Interval,
                token);

        Assert.Equal(
            AudioTransportCommandStatus.NoChange,
            noChange.Status);
        Assert.Equal(seeksBefore, player.SeekCalls);

        var advanced = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        session.StateChanged += () =>
        {
            if (session.GetState().Queue.CurrentEntryId
                == second.EntryId)
            {
                advanced.TrySetResult();
            }
        };
        player.Emit(
            AudioPlaybackState.Ended,
            TimeSpan.FromSeconds(60));

        await advanced.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        Assert.Equal(
            second.EntryId,
            session.GetState().Queue.CurrentEntryId);
    }

    [Fact]
    public async Task Canceling_relative_seek_while_waiting_for_the_gate_keeps_the_playing_source()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("relative-cancel"));
        var player = new Player();
        var playEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePlay = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        player.PlayHook = async (playbackId, cancellationToken) =>
        {
            playEntered.TrySetResult();
            await releasePlay.Task.WaitAsync(cancellationToken);
            return new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Playing,
                TimeSpan.Zero,
                TimeSpan.FromSeconds(60));
        };
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry entry = Entry();
        await session.SetQueueAsync([entry], entry.EntryId, token);
        Task playing = session.PlayAsync(token);
        await playEntered.Task.WaitAsync(token);
        AudioTransportTicket ticket =
            Assert.IsType<AudioTransportTicket>(
                session.TryCreateTransportTicket());
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(
            token);
        Task seeking = session.SeekRelativeAsync(
            ticket,
            -AudioRelativeSeekPolicy.Interval,
            canceled.Token);
        canceled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => seeking);
        releasePlay.TrySetResult();
        await playing.WaitAsync(token);

        Assert.Equal(0, player.SeekCalls);
        Assert.Equal(0, player.StopCalls);
        Assert.False(Assert.Single(access.Leases).Disposed);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
    }

    [Fact]
    public async Task A_lease_from_another_space_is_closed_before_it_can_reach_the_player()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("selected")) { LeaseBinding = Binding("foreign") };
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        await session.SetQueueAsync([Entry()], null, token);

        AudioException failure = await Assert.ThrowsAsync<AudioException>(() => session.PlayAsync(token));

        Assert.Equal(AudioErrorCode.ContextMismatch, failure.Code);
        Assert.True(Assert.Single(access.Leases).Disposed);
        Assert.Equal(0, player.PrepareCalls); Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public async Task Queued_end_cannot_override_an_already_queued_explicit_pause()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("end-pause")); var player = new Player();
        var seekEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSeek = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.SeekHook = async (id, position, ct) =>
        {
            seekEntered.SetResult();
            await releaseSeek.Task.WaitAsync(ct);
            return new(id, AudioPlaybackState.Paused, position, TimeSpan.FromSeconds(60));
        };
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry(), next = Entry();
        await session.SetQueueAsync([first, next], null, token);
        await session.PlayAsync(token);
        Task seeking = session.SeekAsync(TimeSpan.FromSeconds(5), token);
        await seekEntered.Task.WaitAsync(token);
        Task paused = session.PauseAsync(token); // Queued before the Ended observation.
        player.Emit(AudioPlaybackState.Ended, TimeSpan.FromSeconds(60));
        releaseSeek.SetResult();
        await seeking;
        await paused;
        await session.PauseAsync(token); // Drain commands queued by that observation.

        Assert.Equal(first.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, session.GetState().State);
        Assert.Equal(1, access.OpenCalls); Assert.Equal(1, player.PlayCalls);
        Assert.False(Assert.Single(access.Leases).Disposed);
    }

    [Fact]
    public async Task A_late_old_binding_close_cannot_close_a_new_epoch_session_for_the_same_space()
    {
        var token = TestContext.Current.CancellationToken;
        await using var hub = new AudioSessionHub();
        AudioSpaceBinding oldBinding = Binding("epoch");
        var oldPlayer = new Player();
        AudioPlaybackSession old = hub.GetOrCreate(new Access(oldBinding), () => oldPlayer);
        await hub.CloseSpaceAsync(oldBinding, token);
        Assert.True(old.GetState().IsClosed);
        AudioSpaceBinding currentBinding = Binding("epoch");
        Assert.True(oldBinding.SameSpace(currentBinding));
        Assert.False(oldBinding.Matches(currentBinding));
        var currentAccess = new Access(currentBinding); var currentPlayer = new Player();
        AudioPlaybackSession current = hub.GetOrCreate(currentAccess, () => currentPlayer);
        AudioQueueEntry entry = Entry();
        await current.SetQueueAsync([entry], null, token);
        await current.PlayAsync(token);

        await hub.CloseSpaceAsync(oldBinding, token);

        Assert.False(current.GetState().IsClosed);
        Assert.False(currentPlayer.Disposed);
        Assert.False(Assert.Single(currentAccess.Leases).Disposed);
        Assert.Equal(0, currentPlayer.StopCalls);
        Assert.Equal(entry.EntryId, current.GetState().Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, current.GetState().State);
        Assert.Same(current, hub.GetOrCreate(currentAccess,
            () => throw new InvalidOperationException("fixture.late_close_must_not_remove_current_session")));
    }

    [Fact]
    public async Task Repeat_one_uses_the_same_entry_while_explicit_next_still_advances()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("repeat")); var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry(), next = Entry();
        await session.SetQueueAsync([first, next], null, token);
        await session.SetPlaybackOptionsAsync(AudioRepeatMode.One, false, token);
        await session.PlayAsync(token);
        player.Emit(AudioPlaybackState.Ended, TimeSpan.FromSeconds(60));
        Assert.Equal(first.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(2, access.OpenCalls);
        Assert.True(access.Leases[0].Disposed);
        await session.NextAsync(token);
        Assert.Equal(next.EntryId, session.GetState().Queue.CurrentEntryId);
    }

    [Fact]
    public async Task Shuffle_has_one_entry_authority_preserves_current_and_repeat_all_wraps()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("shuffle")); var player = new Player();
        await using var session = new AudioPlaybackSession(access, player, shuffleRandom: new Random(17));
        AudioQueueEntry[] entries = Enumerable.Range(0, 5).Select(_ => Entry()).ToArray();
        await session.SetQueueAsync(entries, entries[2].EntryId, token);
        await session.PlayAsync(token);
        player.Emit(AudioPlaybackState.Playing, TimeSpan.FromSeconds(9));
        await session.SetPlaybackOptionsAsync(AudioRepeatMode.All, true, token);
        AudioSessionState shuffled = session.GetState();
        Guid[] order = shuffled.Queue.PlaybackOrder!.ToArray();
        Assert.Equal(entries.Select(entry => entry.EntryId).Order(), order.Order());
        Assert.Equal(entries[2].EntryId, order[0]);
        Assert.Equal(TimeSpan.FromSeconds(9), shuffled.Position);
        Assert.Equal(1, access.OpenCalls);
        foreach (Guid expected in order.Skip(1))
        {
            await session.NextAsync(token);
            Assert.Equal(expected, session.GetState().Queue.CurrentEntryId);
        }
        Guid last = session.GetState().Queue.CurrentEntryId!.Value;
        await session.NextAsync(token);
        Assert.NotEqual(last, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(entries.Select(entry => entry.EntryId), session.GetState().Queue.Entries.Select(entry => entry.EntryId));
    }

    [Fact]
    public async Task Persistent_roundtrip_uses_no_live_epoch_and_restores_options_paused_before_explicit_play()
    {
        var token = TestContext.Current.CancellationToken;
        AudioSpaceBinding oldBinding = Binding("persistent");
        var oldStore = new MemoryStore(oldBinding); var oldAccess = new Access(oldBinding); var oldPlayer = new Player();
        var old = new AudioPlaybackSession(oldAccess, oldPlayer, oldStore, new Random(3));
        AudioQueueEntry first = Entry(), next = Entry();
        await old.SetQueueAsync([first, next], first.EntryId, token);
        await old.SetPlaybackOptionsAsync(AudioRepeatMode.All, true, token);
        await old.PlayAsync(token);
        oldPlayer.Emit(AudioPlaybackState.Playing, TimeSpan.FromSeconds(31));
        await old.FlushAsync(token);
        await old.CloseAsync(token);
        string json = System.Text.Json.JsonSerializer.Serialize(oldStore.Stored);
        Assert.DoesNotContain("ProcessEpoch", json, StringComparison.Ordinal);
        Assert.DoesNotContain("LegacyOwnerInstanceId", json, StringComparison.Ordinal);
        Assert.DoesNotContain("LeaseId", json, StringComparison.Ordinal);
        AudioStoredSession saved = System.Text.Json.JsonSerializer.Deserialize<AudioStoredSession>(json)!;
        AudioSpaceBinding current = Binding("persistent");
        var store = new MemoryStore(current) { Stored = saved };
        var access = new Access(current); var player = new Player();
        await using var restored = new AudioPlaybackSession(access, player, store);

        await restored.RestoreSavedAsync(token);

        Assert.Equal(AudioPlaybackState.Paused, restored.GetState().State);
        Assert.Null(restored.GetState().Position);
        Assert.Equal(0, access.OpenCalls); Assert.Equal(0, player.PlayCalls);
        Assert.Equal(AudioRepeatMode.All, restored.GetState().Queue.RepeatMode);
        Assert.True(restored.GetState().Queue.Shuffle);
        Assert.Equal(saved.Snapshot.PlaybackOrder, restored.GetState().Queue.PlaybackOrder);
        await restored.PlayAsync(token);
        Assert.Equal(TimeSpan.FromSeconds(31), player.LastResume);
        Assert.Equal(AudioPersistenceStatus.Clean, restored.GetState().Persistence);
    }

    [Fact]
    public async Task Persistent_cas_conflict_does_not_advance_revision_or_dispose_playing_source()
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("conflict"); var store = new MemoryStore(binding);
        var access = new Access(binding); var player = new Player();
        var session = new AudioPlaybackSession(access, player, store);
        await session.SetQueueAsync([Entry()], null, token);
        await session.PlayAsync(token);
        long revision = session.GetState().StoredRevision;
        store.Conflict = true;

        AudioException failure = await Assert.ThrowsAsync<AudioException>(() => session.FlushAsync(token));

        Assert.Equal(AudioErrorCode.PersistenceConflict, failure.Code);
        Assert.Equal(revision, session.GetState().StoredRevision);
        Assert.Equal(AudioPersistenceStatus.Conflict, session.GetState().Persistence);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        Assert.False(Assert.Single(access.Leases).Disposed);
        // Closing still returns real resources; metadata failure is not hidden as a save.
        await session.SetPlaybackOptionsAsync(AudioRepeatMode.All, false, token);
        Assert.Equal(AudioErrorCode.PersistenceConflict,
            (await Assert.ThrowsAsync<AudioException>(() => session.CloseAsync(token))).Code);
        Assert.True(session.GetState().IsClosed);
        Assert.True(Assert.Single(access.Leases).Disposed);
    }

    [Fact]
    public async Task Observer_failure_is_separate_from_actual_playback_and_cleanup()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("observer")); var player = new Player();
        var session = new AudioPlaybackSession(access, player);
        var observerFailure = new InvalidOperationException("fixture.observer_failed");
        int delivered = 0;
        session.StateChanged += () => throw observerFailure;
        session.StateChanged += () => delivered++;
        await session.SetQueueAsync([Entry()], null, token);
        await session.PlayAsync(token);
        player.Emit(AudioPlaybackState.Playing, TimeSpan.FromSeconds(7));
        Assert.True(delivered > 0);
        Assert.Same(observerFailure, session.LastObserverFailure);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        Assert.Equal(TimeSpan.FromSeconds(7), session.GetState().Position);
        await session.CloseAsync(token);
        Assert.True(session.GetState().IsClosed);
        Assert.True(Assert.Single(access.Leases).Disposed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unknown_schema_or_foreign_space_state_cannot_restore_or_open_audio(bool unknownSchema)
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("state-key"); AudioQueueEntry entry = Entry();
        var snapshot = new AudioPersistentSnapshot(unknownSchema ? 99 : 1,
            AudioPersistentSpaceKey.FromBinding(unknownSchema ? binding : Binding("foreign-state")),
            [entry], entry.EntryId, new Dictionary<Guid, AudioSavedProgress>(), AudioRepeatMode.Off, false, [entry.EntryId]);
        var store = new MemoryStore(binding) { Stored = new(1, snapshot) };
        var access = new Access(binding); var player = new Player();
        await using var session = new AudioPlaybackSession(access, player, store);

        Assert.Equal(AudioErrorCode.StateInvalid,
            (await Assert.ThrowsAsync<AudioException>(() => session.RestoreSavedAsync(token))).Code);

        Assert.Equal(0, access.OpenCalls); Assert.Equal(0, player.PlayCalls);
        Assert.Empty(session.GetState().Queue.Entries);
    }

    [Fact]
    public async Task Open_unknown_without_a_returned_lease_keeps_accessor_until_real_dispose_succeeds()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new FailingAccess(Binding("open-unknown")); var player = new Player();
        var session = new AudioPlaybackSession(access, player);
        await session.SetQueueAsync([Entry()], null, token);
        Assert.Equal(AudioErrorCode.ReleaseUnknown,
            (await Assert.ThrowsAsync<AudioException>(() => session.PlayAsync(token))).Code);
        Assert.Equal(AudioPlaybackState.ReleaseUnknown, session.GetState().State);
        Assert.Equal(AudioErrorCode.ReleaseUnknown,
            (await Assert.ThrowsAsync<AudioException>(() => session.CloseAsync(token))).Code);
        Assert.False(session.GetState().IsClosed);
        Assert.True(access.Retained);
        access.AllowRelease = true;
        await session.CloseAsync(token);
        Assert.True(session.GetState().IsClosed);
        Assert.False(access.Retained);
    }

    private sealed class FailingAccess(AudioSpaceBinding binding) : IAudioSourceAccess, IAsyncDisposable
    {
        public AudioSpaceBinding Binding => binding;
        public bool Retained { get; private set; }
        public bool AllowRelease { get; set; }
        public Task<IAudioSourceLease> OpenAsync(AudioAssetReference asset, CancellationToken cancellationToken)
        {
            Retained = true;
            return Task.FromException<IAudioSourceLease>(new AudioException(AudioErrorCode.ReleaseUnknown));
        }
        public ValueTask DisposeAsync()
        {
            if (!AllowRelease) return ValueTask.FromException(new AudioException(AudioErrorCode.ReleaseUnknown));
            Retained = false; return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task Hub_reports_source_ownership_for_fresh_duplicate_and_existing_alias()
    {
        await using var hub = new AudioSessionHub();
        var access = new Access(Binding("adoption"));
        AudioPlaybackSession session = hub.GetOrCreate(access, () => new Player(), out bool createdOwned);
        var fresh = new Access(access.Binding);

        Assert.Same(session, hub.GetOrCreate(fresh,
            () => throw new InvalidOperationException("fixture.unused_adapter"), out bool freshOwned));
        Assert.False(freshOwned);
        Assert.True(createdOwned);
        Assert.Same(session, hub.GetOrCreate(access,
            () => throw new InvalidOperationException("fixture.unused_adapter"), out bool aliasOwned));
        Assert.True(aliasOwned); // Disposing this alias would dispose the current session's access.
        bool wrongOwned = true;
        Assert.Throws<AudioException>(() => hub.GetOrCreate(new Access(Binding("adoption")),
            () => new Player(), out wrongOwned));
        Assert.False(wrongOwned);
    }

    [Fact]
    public async Task Failed_adapter_creation_does_not_adopt_access_or_install_a_queue()
    {
        await using var hub = new AudioSessionHub();
        var access = new Access(Binding("adoption-failed"));
        bool owned = true;
        var primary = new InvalidOperationException("fixture.adapter_creation_failed");
        Assert.Same(primary, Assert.Throws<InvalidOperationException>(() =>
            hub.GetOrCreate(access, () => throw primary, out owned)));
        Assert.False(owned);
        AudioPlaybackSession session = hub.GetOrCreate(access, () => new Player(), out owned);
        Assert.True(owned);
        Assert.Empty(session.GetState().Queue.Entries);
    }

    [Fact]
    public async Task Trusted_restore_metadata_mapping_keeps_position_and_manual_order_without_restoring_a_grant()
    {
        var token = TestContext.Current.CancellationToken;
        AudioSpaceBinding old = Binding("before-restore"), target = RestoredManagedBinding();
        AudioQueueEntry entry = Entry();
        var oldVersion = new AudioSourceVersion(entry.Asset.AssetId, 3, new string('A', 64), 8);
        var original = new AudioPersistentSnapshot(1, AudioPersistentSpaceKey.FromBinding(old), [entry], entry.EntryId,
            new Dictionary<Guid, AudioSavedProgress> { [entry.EntryId] = new(oldVersion, TimeSpan.FromSeconds(33), TimeSpan.FromSeconds(60), false) },
            AudioRepeatMode.All, true, [entry.EntryId]);
        var targetVersion = new AudioSourceVersion(Guid.NewGuid(), 9, new string('A', 64), 8);

        AudioRestoreRebindResult result = AudioRestoreMetadata.Rebind(original, target,
            new Dictionary<Guid, AudioSourceVersion> { [entry.Asset.AssetId] = targetVersion });

        Assert.Empty(result.BlockedEntryIds);
        Assert.True(result.Snapshot.Space.Matches(target));
        Assert.False(original.Space.Matches(target));
        Assert.Equal(entry.EntryId, result.Snapshot.CurrentEntryId);
        Assert.Equal(AudioRepeatMode.All, result.Snapshot.RepeatMode);
        Assert.True(result.Snapshot.Shuffle);
        Assert.Equal(original.PlaybackOrder, result.Snapshot.PlaybackOrder);
        Assert.Equal(TimeSpan.FromSeconds(33), result.Snapshot.Progress[entry.EntryId].Position);
        var access = new Access(target); var player = new Player();
        var store = new MemoryStore(target) { Stored = new(5, result.Snapshot) };
        await using var session = new AudioPlaybackSession(access, player, store);
        await session.RestoreSavedAsync(token);
        Assert.Equal(AudioPlaybackState.Paused, session.GetState().State);
        Assert.Equal(0, access.OpenCalls); Assert.Equal(0, player.PlayCalls);
        await session.PlayAsync(token); // Only the separately supplied target accessor can now return a source.
        Assert.Equal(targetVersion.AssetId, session.GetState().Source!.AssetId);
        Assert.Equal(TimeSpan.FromSeconds(33), player.LastResume);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_unmapped_or_changed_content_preserves_metadata_but_blocks_before_source_open(bool changedContent)
    {
        var token = TestContext.Current.CancellationToken;
        AudioSpaceBinding target = RestoredManagedBinding();
        AudioQueueEntry entry = Entry();
        var source = new AudioSourceVersion(entry.Asset.AssetId, 3, new string('A', 64), 8);
        var original = new AudioPersistentSnapshot(1, AudioPersistentSpaceKey.FromBinding(Binding("blocked-restore")),
            [entry], entry.EntryId, new Dictionary<Guid, AudioSavedProgress>
                { [entry.EntryId] = new(source, TimeSpan.FromSeconds(27), TimeSpan.FromSeconds(60), false) },
            AudioRepeatMode.One, false, [entry.EntryId]);
        var map = new Dictionary<Guid, AudioSourceVersion>();
        if (changedContent) map[entry.Asset.AssetId] = new(Guid.NewGuid(), 8, new string('B', 64), 8);
        AudioRestoreRebindResult result = AudioRestoreMetadata.Rebind(original, target, map);
        Assert.Equal(entry.EntryId, Assert.Single(result.BlockedEntryIds));
        Assert.Equal(TimeSpan.FromSeconds(27), result.Snapshot.Progress[entry.EntryId].Position);
        Assert.Equal(AudioRepeatMode.One, result.Snapshot.RepeatMode);
        var access = new Access(target); var player = new Player();
        var store = new MemoryStore(target) { Stored = new(1, result.Snapshot) };
        await using var session = new AudioPlaybackSession(access, player, store);
        await session.RestoreSavedAsync(token);

        Assert.Equal(AudioErrorCode.RestoreUnmapped,
            (await Assert.ThrowsAsync<AudioException>(() => session.PlayAsync(token))).Code);

        Assert.Equal(AudioPlaybackState.Blocked, session.GetState().State);
        Assert.Equal(0, access.OpenCalls); Assert.Equal(0, player.PlayCalls);
        Assert.Equal(TimeSpan.FromSeconds(27), session.GetState().Queue.Progress[entry.EntryId].Position);
    }

    private static AudioSpaceBinding RestoredManagedBinding() => new(
        WriterSessionReference.ForManaged(new SpaceId(Guid.NewGuid()), Guid.NewGuid(), Guid.NewGuid()),
        new RootIdentity(2, "00000000000000000000000000000002"),
        Path.Combine(AppContext.BaseDirectory, "restored", "space.db"),
        Path.Combine(AppContext.BaseDirectory, "restored", "library"));

    [Fact]
    public async Task Unknown_terminal_position_does_not_restore_the_old_saved_tail_after_flush_and_paused_reopen()
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("terminal-unknown");
        var access = new Access(binding); var player = new Player(); var store = new MemoryStore(binding);
        Guid playbackId = Guid.Empty;
        player.PrepareHook = (id, _) =>
        {
            playbackId = id;
            return Task.FromResult(new AudioPlaybackObservation(id, AudioPlaybackState.Paused,
                TimeSpan.Zero, TimeSpan.FromSeconds(2)));
        };
        var session = new AudioPlaybackSession(access, player, store);
        try
        {
            AudioQueueEntry entry = Entry();
            await session.SetQueueAsync([entry], null, token);
            await session.PlayAsync(token);
            // Suppress auto-next in this case so Ended/Flush/restore can be examined independently.
            await session.PauseAsync(token);
            player.Emit(new(playbackId, AudioPlaybackState.Playing, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(2)));
            AudioSavedProgress valid = session.GetState().Queue.Progress[entry.EntryId];
            Assert.False(valid.Completed);
            await session.FlushAsync(token);

            player.Emit(new(playbackId, AudioPlaybackState.Playing, TimeSpan.FromTicks(712_290_689), TimeSpan.FromSeconds(2)));
            Assert.Null(session.GetState().Position);
            Assert.Equal(valid, session.GetState().Queue.Progress[entry.EntryId]);
            player.Emit(new(playbackId, AudioPlaybackState.Ended, TimeSpan.FromTicks(712_290_689), TimeSpan.FromSeconds(2)));
            Assert.Equal(AudioPlaybackState.Ended, session.GetState().State);
            Assert.Null(session.GetState().Position);
            AudioSavedProgress atEnd = session.GetState().Queue.Progress[entry.EntryId];
            Assert.Equal(TimeSpan.FromSeconds(1.5), atEnd.Position);
            Assert.Equal(TimeSpan.FromSeconds(2), atEnd.Duration);
            await session.FlushAsync(token);
            AudioStoredSession persisted = Assert.IsType<AudioStoredSession>(store.Stored);
            Assert.Equal(atEnd.Completed, persisted.Snapshot.Progress[entry.EntryId].Completed);
            Assert.Equal(TimeSpan.FromSeconds(1.5), persisted.Snapshot.Progress[entry.EntryId].Position);
            await session.CloseAsync(token);
            var current = Binding("terminal-unknown");
            var restoredAccess = new Access(current); var restoredPlayer = new Player();
            var restoredStore = new MemoryStore(current) { Stored = persisted };
            await using var restored = new AudioPlaybackSession(restoredAccess, restoredPlayer, restoredStore);
            await restored.RestoreSavedAsync(token);
            Assert.Equal(AudioPlaybackState.Paused, restored.GetState().State);
            Assert.Equal(0, restoredAccess.OpenCalls); Assert.Equal(0, restoredPlayer.PlayCalls);
            await restored.PlayAsync(token);

            Assert.True(restoredPlayer.LastResume is null || restoredPlayer.LastResume == TimeSpan.Zero,
                $"Unknown terminal position must not resume the old tail; completedAtEnd={atEnd.Completed}, persistedCompleted={persisted.Snapshot.Progress[entry.EntryId].Completed}, resume={restoredPlayer.LastResume}.");
        }
        finally { await session.CloseAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task Repeat_one_after_unknown_terminal_position_does_not_prepare_with_the_old_tail_resume()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("repeat-terminal-unknown")); var player = new Player();
        var preparations = new List<(Guid Id, TimeSpan? Resume)>();
        var secondPrepare = new TaskCompletionSource<TimeSpan?>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.PrepareHook = (id, _) =>
        {
            preparations.Add((id, player.LastResume));
            if (preparations.Count == 2) secondPrepare.TrySetResult(player.LastResume);
            return Task.FromResult(new AudioPlaybackObservation(id, AudioPlaybackState.Paused,
                player.LastResume ?? TimeSpan.Zero, TimeSpan.FromSeconds(2)));
        };
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry entry = Entry();
        await session.SetQueueAsync([entry], null, token);
        await session.SetPlaybackOptionsAsync(AudioRepeatMode.One, false, token);
        await session.PlayAsync(token);
        Guid playbackId = Assert.Single(preparations).Id;
        player.Emit(new(playbackId, AudioPlaybackState.Playing, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(2)));
        Assert.False(session.GetState().Queue.Progress[entry.EntryId].Completed);
        player.Emit(new(playbackId, AudioPlaybackState.Playing, TimeSpan.FromTicks(712_290_689), TimeSpan.FromSeconds(2)));
        Assert.Null(session.GetState().Position);
        Assert.Equal(TimeSpan.FromSeconds(1.5), session.GetState().Queue.Progress[entry.EntryId].Position);

        player.Emit(new(playbackId, AudioPlaybackState.Ended, TimeSpan.FromTicks(712_290_689), TimeSpan.FromSeconds(2)));

        TimeSpan? nextPrepareResume = await secondPrepare.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal(entry.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(2, player.PrepareCalls); Assert.Equal(2, access.OpenCalls);
        Assert.Equal(2, preparations.Count);
        Assert.True(access.Leases[0].Disposed);
        Assert.True(nextPrepareResume is null || nextPrepareResume == TimeSpan.Zero,
            $"RepeatOne must restart without the old 1.5-second tail; nextPrepareResume={nextPrepareResume}.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unknown_end_does_not_fabricate_progress_or_complete_a_different_source_version(bool otherVersionSaved)
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("unknown-end-guard"); var access = new Access(binding); var player = new Player();
        Guid playbackId = Guid.Empty;
        player.PrepareHook = (id, _) =>
        {
            playbackId = id;
            return Task.FromResult(new AudioPlaybackObservation(id, AudioPlaybackState.Paused, null, TimeSpan.FromSeconds(2)));
        };
        player.PlayHook = (id, _) => Task.FromResult(new AudioPlaybackObservation(id, AudioPlaybackState.Playing, null, TimeSpan.FromSeconds(2)));
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry entry = Entry();
        var old = new AudioSavedProgress(new(entry.Asset.AssetId, 3, new string('B', 64), 8),
            TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(2), false);
        if (otherVersionSaved)
            await session.RestoreAsync(new(binding, [entry], entry.EntryId,
                new Dictionary<Guid, AudioSavedProgress> { [entry.EntryId] = old }), token);
        else await session.SetQueueAsync([entry], null, token);
        await session.PlayAsync(token);

        player.Emit(new(playbackId, AudioPlaybackState.Ended, TimeSpan.FromTicks(712_290_689), TimeSpan.FromSeconds(2)));

        Assert.Null(session.GetState().Position);
        if (otherVersionSaved)
        {
            AudioSavedProgress unchanged = Assert.Single(session.GetState().Queue.Progress).Value;
            Assert.Equal(old, unchanged);
            Assert.False(unchanged.Completed);
        }
        else Assert.Empty(session.GetState().Queue.Progress);
    }

    [Fact]
    public async Task Stale_or_closed_terminal_observation_cannot_complete_current_saved_progress()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("stale-terminal")); var player = new Player();
        Guid playbackId = Guid.Empty;
        player.PrepareHook = (id, _) =>
        {
            playbackId = id;
            return Task.FromResult(new AudioPlaybackObservation(id, AudioPlaybackState.Paused, null, TimeSpan.FromSeconds(2)));
        };
        var session = new AudioPlaybackSession(access, player);
        try
        {
            AudioQueueEntry entry = Entry();
            await session.SetQueueAsync([entry], null, token);
            await session.PlayAsync(token);
            player.Emit(new(playbackId, AudioPlaybackState.Playing, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(2)));
            AudioSavedProgress valid = session.GetState().Queue.Progress[entry.EntryId];
            Assert.False(valid.Completed);
            player.Emit(new(Guid.NewGuid(), AudioPlaybackState.Ended, null, TimeSpan.FromSeconds(2)));
            Assert.Equal(valid, session.GetState().Queue.Progress[entry.EntryId]);
            await session.CloseAsync(token);
            player.Emit(new(playbackId, AudioPlaybackState.Ended, null, TimeSpan.FromSeconds(2)));
            Assert.Equal(valid, session.GetState().Queue.Progress[entry.EntryId]);
        }
        finally { await session.CloseAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task Restored_unopened_selection_opens_only_for_explicit_transport_play()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("transport-unopened"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry entry = Entry();
        await session.SetQueueAsync([entry], entry.EntryId, token);
        AudioTransportTicket ticket = Assert.IsType<AudioTransportTicket>(
            session.TryCreateTransportTicket());

        AudioTransportCommandResult pause =
            await session.ExecuteTransportCommandAsync(
                ticket,
                AudioTransportCommand.Pause,
                requestedPosition: null,
                token);

        Assert.Equal(AudioTransportCommandStatus.NoChange, pause.Status);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);

        AudioTransportCommandResult play =
            await session.ExecuteTransportCommandAsync(
                ticket,
                AudioTransportCommand.Play,
                requestedPosition: null,
                token);

        Assert.Equal(AudioTransportCommandStatus.Applied, play.Status);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(1, player.PrepareCalls);
        Assert.Equal(1, player.PlayCalls);
    }

    [Fact]
    public async Task Revoked_bridge_admission_cannot_commit_or_open_the_source()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("transport-admission"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry entry = Entry();
        await session.SetQueueAsync([entry], entry.EntryId, token);
        AudioTransportTicket ticket = Assert.IsType<AudioTransportTicket>(
            session.TryCreateTransportTicket());
        var revoked = new AudioTransportAdmission(ticket);
        Assert.True(revoked.TryRevoke());

        AudioTransportCommandResult blocked =
            await session.ExecuteTransportCommandAsync(
                ticket,
                revoked,
                AudioTransportCommand.Play,
                requestedPosition: null,
                token);

        Assert.Equal(AudioTransportCommandStatus.Unavailable, blocked.Status);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
        Assert.Equal(AudioTransportCommandStatus.Applied,
            (await session.ExecuteTransportCommandAsync(
                ticket,
                new AudioTransportAdmission(ticket),
                AudioTransportCommand.Play,
                requestedPosition: null,
                token)).Status);
        Assert.Equal(1, access.OpenCalls);
    }

    [Fact]
    public async Task Transport_next_and_previous_reject_unavailable_endpoints_without_changing_ticket()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("transport-endpoints"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry(), second = Entry();
        await session.SetQueueAsync([first, second], first.EntryId, token);
        AudioTransportTicket firstTicket = Assert.IsType<AudioTransportTicket>(
            session.TryCreateTransportTicket());

        AudioTransportCommandResult previous =
            await session.ExecuteTransportCommandAsync(
                firstTicket,
                AudioTransportCommand.Previous,
                requestedPosition: null,
                token);

        Assert.Equal(AudioTransportCommandStatus.NoChange, previous.Status);
        Assert.Equal(first.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(AudioTransportCommandStatus.Applied,
            (await session.ExecuteTransportCommandAsync(
                firstTicket,
                AudioTransportCommand.Play,
                requestedPosition: null,
                token)).Status);

        await session.SetQueueAsync([first, second], second.EntryId, token);
        AudioTransportTicket lastTicket = Assert.IsType<AudioTransportTicket>(
            session.TryCreateTransportTicket());
        AudioTransportCommandResult next =
            await session.ExecuteTransportCommandAsync(
                lastTicket,
                AudioTransportCommand.Next,
                requestedPosition: null,
                token);

        Assert.Equal(AudioTransportCommandStatus.NoChange, next.Status);
        Assert.Equal(second.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(AudioTransportCommandStatus.Applied,
            (await session.ExecuteTransportCommandAsync(
                lastTicket,
                AudioTransportCommand.Play,
                requestedPosition: null,
                token)).Status);
    }

    [Fact]
    public async Task Transport_ticket_from_before_automatic_advance_cannot_touch_next_track()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("transport-advance"));
        var player = new Player();
        var advanced = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int playCalls = 0;
        player.PlayHook = (playbackId, _) =>
        {
            if (Interlocked.Increment(ref playCalls) == 2)
            {
                advanced.TrySetResult();
            }
            return Task.FromResult(new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Playing,
                TimeSpan.Zero,
                TimeSpan.FromSeconds(60)));
        };
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry(), second = Entry();
        await session.SetQueueAsync([first, second], first.EntryId, token);
        await session.PlayAsync(token);
        AudioTransportTicket oldTicket = Assert.IsType<AudioTransportTicket>(
            session.TryCreateTransportTicket());

        player.Emit(AudioPlaybackState.Ended, TimeSpan.FromSeconds(60));
        await advanced.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        AudioTransportCommandResult pause =
            await session.ExecuteTransportCommandAsync(
                oldTicket,
                AudioTransportCommand.Pause,
                requestedPosition: null,
                token);

        Assert.Equal(AudioTransportCommandStatus.StaleTarget, pause.Status);
        Assert.Equal(second.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(2, player.PlayCalls);
        Assert.Equal(2, access.Leases.Count);
        Assert.True(access.Leases[0].Disposed);
        Assert.False(access.Leases[1].Disposed);
    }

    [Fact]
    public async Task Same_asset_reselection_invalidates_an_unopened_transport_ticket()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("transport-reselect"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry(), second = Entry();
        await session.SetQueueAsync([first, second], first.EntryId, token);
        AudioTransportTicket oldTicket = Assert.IsType<AudioTransportTicket>(
            session.TryCreateTransportTicket());

        await session.SetQueueAsync([first, second], second.EntryId, token);
        await session.SetQueueAsync([first, second], first.EntryId, token);
        AudioTransportCommandResult stale =
            await session.ExecuteTransportCommandAsync(
                oldTicket,
                AudioTransportCommand.Next,
                requestedPosition: null,
                token);

        Assert.Equal(AudioTransportCommandStatus.StaleTarget, stale.Status);
        Assert.Equal(first.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public async Task Transport_play_and_seek_reject_states_the_visible_controls_cannot_send()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("transport-capability"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry entry = Entry();
        await session.SetQueueAsync([entry], entry.EntryId, token);
        AudioTransportTicket unopened = Assert.IsType<AudioTransportTicket>(
            session.TryCreateTransportTicket());

        Assert.Equal(AudioTransportCommandStatus.NoChange,
            (await session.ExecuteTransportCommandAsync(
                unopened,
                AudioTransportCommand.Seek,
                TimeSpan.FromSeconds(1),
                token)).Status);
        await session.PlayAsync(token);
        AudioTransportTicket playing = Assert.IsType<AudioTransportTicket>(
            session.TryCreateTransportTicket());

        Assert.Equal(AudioTransportCommandStatus.NoChange,
            (await session.ExecuteTransportCommandAsync(
                playing,
                AudioTransportCommand.Play,
                requestedPosition: null,
                token)).Status);
        Assert.Equal(1, player.PlayCalls);
        Assert.Equal(AudioTransportCommandStatus.NoChange,
            (await session.ExecuteTransportCommandAsync(
                playing,
                AudioTransportCommand.Seek,
                TimeSpan.FromSeconds(-1),
                token)).Status);
        Assert.Equal(AudioTransportCommandStatus.NoChange,
            (await session.ExecuteTransportCommandAsync(
                playing,
                AudioTransportCommand.Seek,
                TimeSpan.FromSeconds(61),
                token)).Status);
        Assert.Equal(0, player.SeekCalls);
        Assert.Equal(AudioTransportCommandStatus.Applied,
            (await session.ExecuteTransportCommandAsync(
                playing,
                AudioTransportCommand.Seek,
                TimeSpan.Zero,
                token)).Status);
        Assert.Equal(1, player.SeekCalls);
        Assert.Equal(AudioTransportCommandStatus.Applied,
            (await session.ExecuteTransportCommandAsync(
                playing,
                AudioTransportCommand.Seek,
                TimeSpan.FromSeconds(1),
                token)).Status);
        Assert.Equal(2, player.SeekCalls);

        var zeroDurationPlayer = new Player
        {
            PlaybackDuration = TimeSpan.Zero
        };
        await using (var zeroDurationSession =
            new AudioPlaybackSession(access, zeroDurationPlayer))
        {
            await zeroDurationSession.SetQueueAsync(
                [entry],
                entry.EntryId,
                token);
            await zeroDurationSession.PlayAsync(token);
            AudioTransportTicket zeroDuration = Assert.IsType<AudioTransportTicket>(
                zeroDurationSession.TryCreateTransportTicket());

            Assert.Equal(AudioTransportCommandStatus.NoChange,
                (await zeroDurationSession.ExecuteTransportCommandAsync(
                    zeroDuration,
                    AudioTransportCommand.Seek,
                    TimeSpan.Zero,
                    token)).Status);
            Assert.Equal(0, zeroDurationPlayer.SeekCalls);
        }

        var unknownDurationPlayer = new Player
        {
            PlaybackDuration = null
        };
        await using (var unknownDurationSession =
            new AudioPlaybackSession(access, unknownDurationPlayer))
        {
            await unknownDurationSession.SetQueueAsync(
                [entry],
                entry.EntryId,
                token);
            await unknownDurationSession.PlayAsync(token);
            AudioTransportTicket unknownDuration = Assert.IsType<AudioTransportTicket>(
                unknownDurationSession.TryCreateTransportTicket());

            Assert.Equal(AudioTransportCommandStatus.NoChange,
                (await unknownDurationSession.ExecuteTransportCommandAsync(
                    unknownDuration,
                    AudioTransportCommand.Seek,
                    TimeSpan.Zero,
                    token)).Status);
            Assert.Equal(0, unknownDurationPlayer.SeekCalls);
        }
    }

    [Fact]
    public async Task Closed_session_returns_unavailable_to_waiting_transport_but_not_caller_cancel()
    {
        var token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("transport-close-wait");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(access, player, store);
        await session.RestoreSavedAsync(token);
        AudioQueueEntry entry = Entry();
        await session.SetQueueAsync([entry], entry.EntryId, token);
        AudioTransportTicket ticket = Assert.IsType<AudioTransportTicket>(
            session.TryCreateTransportTicket());
        var loadStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        store.LoadHook = async cancellationToken =>
        {
            loadStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return null;
        };
        Task restoring = session.RestoreSavedAsync(CancellationToken.None);
        await loadStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        Task<AudioTransportCommandResult> waiting =
            session.ExecuteTransportCommandAsync(
                ticket,
                AudioTransportCommand.Next,
                requestedPosition: null,
                CancellationToken.None);

        Task closing = session.CloseAsync(CancellationToken.None);

        AudioTransportCommandResult unavailable = await waiting;
        Assert.Equal(AudioTransportCommandStatus.Unavailable, unavailable.Status);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await restoring);
        await closing;
        using var callerCancellation = new CancellationTokenSource();
        callerCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await session.ExecuteTransportCommandAsync(
                ticket,
                AudioTransportCommand.Next,
                requestedPosition: null,
                callerCancellation.Token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Guarded_queue_selection_switches_exact_entry_with_live_transport_state(
        bool playTarget)
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("guarded-live-state");
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry target = Entry();
        AudioQueueEntry third = Entry();
        await session.SetQueueAsync([first, target, third], first.EntryId, token);
        await session.PlayAsync(token);
        await session.SetVolumeAsync(0.4, isMuted: true, token);
        AudioTransportTicket rateTicket =
            Assert.IsType<AudioTransportTicket>(
                session.TryCreateTransportTicket());
        await session.SetPlaybackRateAsync(rateTicket, 1.25, token);
        if (!playTarget)
        {
            await session.PauseAsync(token);
        }

        AudioSessionState before = session.GetState();
        int openCalls = access.OpenCalls;
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;

        AudioQueueEntrySelectionResult result =
            await session.SelectQueueEntryIfQueueRevisionAsync(
                target,
                before.QueueRevision,
                token);

        AudioSessionState after = session.GetState();
        Assert.Equal(
            AudioQueueEntrySelectionStatus.Selected,
            result.Status);
        Assert.Equal(target.EntryId, result.EntryId);
        Assert.Equal(after.QueueRevision, result.QueueRevision);
        Assert.True(after.QueueRevision > before.QueueRevision);
        Assert.Equal(target.EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(
            playTarget
                ? AudioPlaybackState.Playing
                : AudioPlaybackState.Paused,
            after.State);
        Assert.Equal(
            [first.EntryId, target.EntryId, third.EntryId],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(before.Volume, after.Volume);
        Assert.True(after.IsMuted);
        Assert.Equal(before.PlaybackRate, after.PlaybackRate);
        Assert.Equal(
            openCalls + (playTarget ? 1 : 0),
            access.OpenCalls);
        Assert.Equal(
            prepareCalls + (playTarget ? 1 : 0),
            player.PrepareCalls);
        Assert.Equal(
            playCalls + (playTarget ? 1 : 0),
            player.PlayCalls);
    }

    [Fact]
    public async Task Explicit_queue_reselection_rechecks_cancellation_before_releasing_the_source()
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("row-reselect");
        var access = new Access(binding);
        var player = new Player();
        var store = new MemoryStore(binding);
        await using var session = new AudioPlaybackSession(access, player, store);
        var entry = Entry();
        await session.SetQueueAsync([entry], entry.EntryId, token);
        await session.PlayAsync(token);
        await session.FlushAsync(token);
        var before = session.GetState();
        var saved = store.Stored;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            session.SelectQueueEntryIfQueueRevisionAsync(entry, before.QueueRevision, cancellation.Token, () =>
            {
                cancellation.Cancel();
                return true;
            }, reselectCurrent: true));
        Assert.Equal(before.QueueRevision, session.GetState().QueueRevision);
        Assert.Same(saved, store.Stored);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        Assert.Equal(0, player.StopCalls);

        var selected = await session.SelectQueueEntryIfQueueRevisionAsync(
            entry, before.QueueRevision, token, reselectCurrent: true);
        Assert.Equal(AudioQueueEntrySelectionStatus.Selected, selected.Status);
        Assert.Equal(before.QueueRevision + 1, session.GetState().QueueRevision);
        Assert.Equal(2, access.OpenCalls);
        Assert.Equal(1, player.StopCalls);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
    }

    [Fact]
    public async Task Guarded_queue_selection_rejects_stale_current_and_closed_without_side_effects()
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding("guarded-invalid");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(access, player, store);
        await session.RestoreSavedAsync(token);
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        await session.SetQueueAsync([first, second], first.EntryId, token);
        long staleRevision = session.GetState().QueueRevision;
        await session.SelectAsync(first.EntryId, play: true, token);
        AudioSessionState before = session.GetState();
        long storedRevision = store.Stored?.Revision ?? 0;
        int openCalls = access.OpenCalls;
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        int stopCalls = player.StopCalls;

        AudioQueueEntrySelectionResult stale =
            await session.SelectQueueEntryIfQueueRevisionAsync(
                second,
                staleRevision,
                token);
        AudioQueueEntrySelectionResult current =
            await session.SelectQueueEntryIfQueueRevisionAsync(
                first,
                before.QueueRevision,
                token);

        AudioSessionState unchanged = session.GetState();
        Assert.Equal(AudioQueueEntrySelectionStatus.Stale, stale.Status);
        Assert.Equal(
            AudioQueueEntrySelectionStatus.AlreadyCurrent,
            current.Status);
        Assert.Equal(before.QueueRevision, unchanged.QueueRevision);
        Assert.Equal(before.Queue.CurrentEntryId, unchanged.Queue.CurrentEntryId);
        Assert.Equal(before.State, unchanged.State);
        Assert.Equal(before.Position, unchanged.Position);
        Assert.Equal(openCalls, access.OpenCalls);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(stopCalls, player.StopCalls);
        Assert.Equal(storedRevision, store.Stored?.Revision ?? 0);

        await session.CloseAsync(token);
        AudioQueueEntrySelectionResult closed =
            await session.SelectQueueEntryIfQueueRevisionAsync(
                second,
                before.QueueRevision,
                token);
        Assert.Equal(AudioQueueEntrySelectionStatus.Closed, closed.Status);
        Assert.True(session.GetState().IsClosed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Guarded_queue_selection_uses_state_after_queued_play_or_pause(
        bool queuedPlay)
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("guarded-queued-state"));
        var player = new Player();
        var rateEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry target = Entry();
        await session.SetQueueAsync([first, target], first.EntryId, token);
        await session.PlayAsync(token);
        if (queuedPlay)
        {
            await session.PauseAsync(token);
        }

        long expectedRevision = session.GetState().QueueRevision;
        AudioTransportTicket ticket =
            Assert.IsType<AudioTransportTicket>(
                session.TryCreateTransportTicket());
        player.PlaybackRateHook = async (id, rate, cancellationToken) =>
        {
            _ = id;
            _ = rate;
            rateEntered.TrySetResult();
            await releaseRate.Task.WaitAsync(cancellationToken);
            return new AudioPlaybackRateSettings(1.5);
        };
        Task rate = session.SetPlaybackRateAsync(
            ticket,
            1.5,
            token);
        await rateEntered.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);

        int playCalls = player.PlayCalls;
        int prepareCalls = player.PrepareCalls;
        Task prior = queuedPlay
            ? session.PlayAsync(token)
            : session.PauseAsync(token);
        Task<AudioQueueEntrySelectionResult> guarded =
            session.SelectQueueEntryIfQueueRevisionAsync(
                target,
                expectedRevision,
                token);
        releaseRate.SetResult();

        await rate;
        await prior;
        AudioQueueEntrySelectionResult result = await guarded;
        AudioSessionState after = session.GetState();
        Assert.Equal(
            AudioQueueEntrySelectionStatus.Selected,
            result.Status);
        Assert.Equal(target.EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(
            queuedPlay
                ? AudioPlaybackState.Playing
                : AudioPlaybackState.Paused,
            after.State);
        Assert.Equal(
            [first.EntryId, target.EntryId],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(
            playCalls + (queuedPlay ? 2 : 0),
            player.PlayCalls);
        Assert.Equal(
            prepareCalls + (queuedPlay ? 1 : 0),
            player.PrepareCalls);
    }

    [Fact]
    public async Task Guarded_queue_selection_ahead_of_same_target_does_not_reopen_it()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("guarded-same-target-ahead"));
        var player = new Player();
        var rateEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry target = Entry();
        await session.SetQueueAsync([first, target], first.EntryId, token);
        await session.PlayAsync(token);
        long expectedRevision = session.GetState().QueueRevision;
        AudioTransportTicket ticket =
            Assert.IsType<AudioTransportTicket>(
                session.TryCreateTransportTicket());
        player.PlaybackRateHook = async (id, rate, cancellationToken) =>
        {
            _ = id;
            _ = rate;
            rateEntered.TrySetResult();
            await releaseRate.Task.WaitAsync(cancellationToken);
            return new AudioPlaybackRateSettings(1.5);
        };
        Task rate = session.SetPlaybackRateAsync(
            ticket,
            1.5,
            token);
        await rateEntered.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);

        Task ahead = session.SelectAsync(
            target.EntryId,
            play: true,
            token);
        Task<AudioQueueEntrySelectionResult> late =
            session.SelectQueueEntryIfQueueRevisionAsync(
                target,
                expectedRevision,
                token);
        releaseRate.SetResult();

        await rate;
        await ahead;
        AudioQueueEntrySelectionResult lateResult = await late;
        AudioSessionState after = session.GetState();
        Assert.Equal(
            AudioQueueEntrySelectionStatus.Stale,
            lateResult.Status);
        Assert.Equal(target.EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(expectedRevision + 1, after.QueueRevision);
        Assert.Equal(2, access.OpenCalls);
        Assert.Equal(2, player.PrepareCalls);
        Assert.Equal(2, player.PlayCalls);
        Assert.Equal(1, player.StopCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Non_advancing_guarded_selection_does_not_cancel_ended_automatic_advance(
        bool currentRequest)
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("guarded-ended"));
        var player = new Player();
        var rateEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry first = Entry();
        AudioQueueEntry next = Entry();
        await session.SetQueueAsync([first, next], first.EntryId, token);
        await session.SelectAsync(first.EntryId, play: true, token);
        AudioSessionState before = session.GetState();
        AudioTransportTicket ticket =
            Assert.IsType<AudioTransportTicket>(
                session.TryCreateTransportTicket());
        player.PlaybackRateHook = async (id, rate, cancellationToken) =>
        {
            _ = id;
            _ = rate;
            rateEntered.TrySetResult();
            await releaseRate.Task.WaitAsync(cancellationToken);
            return new AudioPlaybackRateSettings(1.5);
        };
        Task rate = session.SetPlaybackRateAsync(
            ticket,
            1.5,
            token);
        await rateEntered.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        var advanced = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        session.StateChanged += () =>
        {
            AudioSessionState state = session.GetState();
            if (state.Queue.CurrentEntryId == next.EntryId
                && state.State == AudioPlaybackState.Playing)
            {
                advanced.TrySetResult();
            }
        };

        Task<AudioQueueEntrySelectionResult> guard =
            session.SelectQueueEntryIfQueueRevisionAsync(
                currentRequest ? first : next,
                currentRequest
                    ? before.QueueRevision
                    : before.QueueRevision - 1,
                token);
        Assert.False(guard.IsCompleted);
        player.Emit(
            AudioPlaybackState.Ended,
            TimeSpan.FromSeconds(60));
        releaseRate.SetResult();

        await rate;
        AudioQueueEntrySelectionResult result = await guard;
        await advanced.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        AudioSessionState after = session.GetState();
        Assert.Equal(
            currentRequest
                ? AudioQueueEntrySelectionStatus.AlreadyCurrent
                : AudioQueueEntrySelectionStatus.Stale,
            result.Status);
        Assert.Equal(next.EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(2, player.PlayCalls);
        Assert.Equal(1, player.StopCalls);
        Assert.Equal(before.QueueRevision + 1, after.QueueRevision);
    }

    private sealed class MemoryStore(AudioSpaceBinding binding) : IAudioQueueProgressStore
    {
        public AudioSpaceBinding Binding => binding;
        public AudioStoredSession? Stored { get; set; }
        public bool Conflict { get; set; }
        public Func<CancellationToken, Task<AudioStoredSession?>>? LoadHook { get; set; }
        public Func<
            long,
            AudioPersistentSnapshot,
            CancellationToken,
            Task<AudioStateSaveResult>>? SaveHook { get; set; }
        public Task<AudioStoredSession?> LoadAsync(
            CancellationToken cancellationToken) =>
            LoadHook?.Invoke(cancellationToken) ?? Task.FromResult(Stored);
        public Task<AudioStateSaveResult> SaveAsync(long expectedRevision, AudioPersistentSnapshot snapshot, CancellationToken cancellationToken)
        {
            if (SaveHook is not null)
            {
                return SaveHook(
                    expectedRevision,
                    snapshot,
                    cancellationToken);
            }
            long actual = Stored?.Revision ?? 0;
            if (Conflict || actual != expectedRevision)
                return Task.FromResult(new AudioStateSaveResult(AudioStateSaveStatus.VersionConflict, actual));
            Stored = new(actual + 1, snapshot);
            return Task.FromResult(new AudioStateSaveResult(AudioStateSaveStatus.Saved, actual + 1));
        }
    }

    private static AudioQueueEntry Entry() => new(Guid.NewGuid(), new(Guid.NewGuid(), 3));
    private static AudioSpaceBinding Binding(string name) => new(
        WriterSessionReference.ForLegacy(new LegacyOwnerInstanceId(Guid.NewGuid()), Guid.NewGuid(), Guid.NewGuid()),
        new RootIdentity(1, "00000000000000000000000000000001"), Path.Combine(AppContext.BaseDirectory, name + ".db"),
        Path.Combine(AppContext.BaseDirectory, name + "-library"));

    private sealed class Access(AudioSpaceBinding binding, List<string>? events = null)
        : IAudioSourceAccess, IAudioSourceAccessSameContentRebind
    {
        public AudioSpaceBinding Binding => binding;
        public string Sha { get; init; } = new('A', 64);
        public AudioSpaceBinding? LeaseBinding { get; init; }
        public Func<AudioAssetReference, int, AudioSourceVersion>? VersionFactory { get; set; }
        public int OpenCalls { get; private set; }
        public int RebindCalls { get; private set; }
        public AudioSourceVersion? LastRebindProof { get; private set; }
        public List<Lease> Leases { get; } = [];
        public Task<IAudioSourceLease> OpenAsync(AudioAssetReference asset, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); OpenCalls++;
            AudioSourceVersion version = NextVersion(asset);
            if (version.MetadataVersion != asset.ExpectedMetadataVersion)
                throw new AudioException(AudioErrorCode.SourceChanged);
            var lease = new Lease(LeaseBinding ?? binding, version, events);
            Leases.Add(lease); return Task.FromResult<IAudioSourceLease>(lease);
        }

        public Task<IAudioSourceLease> OpenSameContentAsync(
            AudioAssetReference staleAsset,
            AudioSourceVersion verifiedContent,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RebindCalls++;
            LastRebindProof = verifiedContent;
            if (verifiedContent.AssetId != staleAsset.AssetId
                || verifiedContent.MetadataVersion
                    != staleAsset.ExpectedMetadataVersion)
            {
                throw new AudioException(AudioErrorCode.SourceChanged);
            }

            AudioSourceVersion version = NextVersion(staleAsset);
            if (version.AssetId != staleAsset.AssetId
                || version.MetadataVersion
                    <= staleAsset.ExpectedMetadataVersion)
            {
                throw new AudioException(AudioErrorCode.SourceChanged);
            }

            var lease = new Lease(
                LeaseBinding ?? binding,
                version,
                events);
            Leases.Add(lease);
            return Task.FromResult<IAudioSourceLease>(lease);
        }

        private AudioSourceVersion NextVersion(AudioAssetReference asset)
        {
            int visit = OpenCalls + RebindCalls;
            return VersionFactory?.Invoke(asset, visit)
                ?? new(
                    asset.AssetId,
                    asset.ExpectedMetadataVersion,
                    Sha,
                    8);
        }
    }
    private sealed class Lease(AudioSpaceBinding binding, AudioSourceVersion version, List<string>? events) : IAudioSourceLease
    {
        public AudioSpaceBinding Binding => binding;
        public AudioSourceVersion Version => version;
        public Stream Content { get; } = new MemoryStream(new byte[8], writable: false);
        public string? ContentType => null;
        public bool Disposed { get; private set; }
        public async ValueTask DisposeAsync() { events?.Add("source.dispose"); await Content.DisposeAsync(); Disposed = true; }
    }
    private sealed class Player(List<string>? events = null)
        : IAudioPlaybackAdapter,
          IAudioPlaybackVolumeAdapter,
          IAudioPlaybackRateAdapter
    {
        public event Action<AudioPlaybackObservation>? PlaybackChanged;
        public AudioPlaybackState PrepareState { get; init; } = AudioPlaybackState.Paused;
        public AudioPlaybackState PlayState { get; init; } = AudioPlaybackState.Playing;
        public TimeSpan? PlaybackDuration { get; init; } = TimeSpan.FromSeconds(60);
        public Func<Guid, CancellationToken, Task<AudioPlaybackObservation>>? PrepareHook { get; set; }
        public Func<Guid, CancellationToken, Task<AudioPlaybackObservation>>? PlayHook { get; set; }
        public Func<double, bool, CancellationToken, Task<AudioPlaybackSettings>>?
            VolumeHook { get; set; }
        public Func<Guid, double, CancellationToken,
            Task<AudioPlaybackRateSettings>>?
            PlaybackRateHook { get; set; }
        public Func<Guid, TimeSpan, CancellationToken, Task<AudioPlaybackObservation>>? SeekHook { get; set; }
        public Exception? StopFailure { get; set; }
        public int PrepareCalls { get; private set; }
        public int PlayCalls { get; private set; }
        public int SeekCalls { get; private set; }
        public int StopCalls { get; private set; }
        public int VolumeCalls { get; private set; }
        public int PlaybackRateCalls { get; private set; }
        public bool Disposed { get; private set; }
        public TimeSpan? LastResume { get; private set; }
        public AudioPlaybackSettings Volume { get; private set; } =
            new(1.0, false);
        public double PlaybackRate { get; set; } =
            AudioPlaybackRateOptions.Default;
        public Guid CurrentPlaybackId => _id;
        private Guid _id;
        private TimeSpan _position;
        public Task<AudioPlaybackObservation> PrepareAsync(Guid playbackId, IAudioSourceLease source,
            TimeSpan? resumePosition, CancellationToken cancellationToken)
        {
            PrepareCalls++; _id = playbackId; LastResume = resumePosition; _position = resumePosition ?? TimeSpan.Zero;
            return PrepareHook?.Invoke(playbackId, cancellationToken) ?? Task.FromResult(new AudioPlaybackObservation(playbackId,
                PrepareState, PrepareState == AudioPlaybackState.Paused ? _position : null,
                PrepareState == AudioPlaybackState.Paused ? PlaybackDuration : null,
                PlaybackRate: PlaybackRate));
        }
        public Task<AudioPlaybackObservation> PlayAsync(Guid playbackId, CancellationToken cancellationToken)
        {
            PlayCalls++;
            return PlayHook?.Invoke(playbackId, cancellationToken)
                ?? Task.FromResult(new AudioPlaybackObservation(
                    playbackId,
                    PlayState,
                    _position,
                    PlaybackDuration,
                    PlaybackRate: PlaybackRate));
        }
        public Task<AudioPlaybackObservation> PauseAsync(Guid playbackId, CancellationToken cancellationToken) =>
            Task.FromResult(new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Paused,
                _position,
                PlaybackDuration,
                PlaybackRate: PlaybackRate));
        public Task<AudioPlaybackObservation> SeekAsync(Guid playbackId, TimeSpan position, CancellationToken cancellationToken)
        {
            SeekCalls++;
            _position = position;
            return SeekHook?.Invoke(playbackId, position, cancellationToken)
                ?? Task.FromResult(new AudioPlaybackObservation(
                    playbackId,
                    AudioPlaybackState.Paused,
                    position,
                    PlaybackDuration,
                    PlaybackRate: PlaybackRate));
        }
        public Task StopAsync(CancellationToken cancellationToken)
        { StopCalls++; events?.Add("stop"); return StopFailure is null ? Task.CompletedTask : Task.FromException(StopFailure); }
        public Task<AudioPlaybackSettings> SetVolumeAsync(
            double volume,
            bool isMuted,
            CancellationToken cancellationToken)
        {
            VolumeCalls++;
            if (VolumeHook is { } hook)
                return hook(volume, isMuted, cancellationToken);
            Volume = new AudioPlaybackSettings(volume, isMuted);
            return Task.FromResult(Volume);
        }
        public Task<AudioPlaybackRateSettings> SetPlaybackRateAsync(
            Guid playbackId,
            double rate,
            CancellationToken cancellationToken)
        {
            PlaybackRateCalls++;
            if (PlaybackRateHook is { } hook)
            {
                return hook(
                    playbackId,
                    rate,
                    cancellationToken);
            }
            PlaybackRate = rate;
            return Task.FromResult(
                new AudioPlaybackRateSettings(rate));
        }
        public ValueTask DisposeAsync() { Disposed = true; events?.Add("player.dispose"); return ValueTask.CompletedTask; }
        public void Emit(AudioPlaybackState state, TimeSpan position) =>
            Emit(new(
                _id,
                state,
                position,
                PlaybackDuration,
                PlaybackRate: PlaybackRate));
        public void Emit(AudioPlaybackObservation observation) => PlaybackChanged?.Invoke(observation);
    }

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        CancellationToken cancellationToken)
    {
        DateTimeOffset deadline =
            DateTimeOffset.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline)
                throw new TimeoutException(
                    "Condition was not reached.");
            await Task.Delay(10, cancellationToken);
        }
    }
}

internal static class AudioTransportSessionTestExtensions
{
    public static Task<AudioTransportCommandResult> ExecuteTransportCommandAsync(
        this AudioPlaybackSession session,
        AudioTransportTicket ticket,
        AudioTransportCommand command,
        TimeSpan? requestedPosition,
        CancellationToken token) =>
        session.ExecuteTransportCommandAsync(
            ticket,
            new AudioTransportAdmission(ticket),
            command,
            requestedPosition,
            token);
}
