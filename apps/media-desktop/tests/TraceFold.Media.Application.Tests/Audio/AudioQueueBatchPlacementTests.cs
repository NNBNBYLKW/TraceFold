using System.Reflection;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Spaces;
using Xunit;

namespace TraceFold.Media.Application.Tests.Audio;

/// <summary>
/// Pure supplied source-access, playback-adapter and in-memory store fixtures.
/// These tests exercise the Application audio queue seam only; they do not open
/// a real file, database, codec, playback device or GUI.
/// </summary>
public sealed class AudioQueueBatchPlacementTests
{
    [Fact]
    public async Task Batch_place_moves_existing_entries_by_original_id_and_persists_order_and_progress()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("batch-place-persist");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();

        AudioQueueEntry first = Entry();
        AudioQueueEntry current = Entry();
        AudioQueueEntry untouchedBefore = Entry();
        Guid assetA = Guid.NewGuid();
        Guid assetB = Guid.NewGuid();
        AudioQueueEntry existingA = new(
            Guid.NewGuid(),
            new AudioAssetReference(assetA, 7));
        AudioQueueEntry untouchedAfter = Entry();
        AudioQueueEntry existingB = new(
            Guid.NewGuid(),
            new AudioAssetReference(assetB, 8));
        AudioQueueEntry[] initial =
        [
            first,
            current,
            untouchedBefore,
            existingA,
            untouchedAfter,
            existingB
        ];
        var savedProgress = new AudioSavedProgress(
            new AudioSourceVersion(
                assetA,
                7,
                new string('B', 64),
                8),
            TimeSpan.FromSeconds(12.25),
            TimeSpan.FromSeconds(60),
            Completed: false);
        store.Stored = new AudioStoredSession(
            4,
            new AudioPersistentSnapshot(
                AudioPersistentSnapshot.CurrentSchemaVersion,
                AudioPersistentSpaceKey.FromBinding(binding),
                initial,
                current.EntryId,
                new Dictionary<Guid, AudioSavedProgress>
                {
                    [existingA.EntryId] = savedProgress
                },
                AudioRepeatMode.Off,
                Shuffle: false,
                initial.Select(entry => entry.EntryId).ToArray()));

        await using var session =
            new AudioPlaybackSession(access, player, store);
        await session.RestoreSavedAsync(token);
        AudioSessionState before = session.GetState();
        int savesBefore = store.SaveCalls;
        long commandRevisionBefore = CommandRevision(session);

        AudioQueueEntry candidateA = new(
            assetA,
            new AudioAssetReference(assetA, 7));
        Guid newAsset = Guid.NewGuid();
        AudioQueueEntry inserted = Entry(
            entryId: newAsset,
            assetId: newAsset,
            version: 9);
        AudioQueueEntry candidateB = new(
            assetB,
            new AudioAssetReference(assetB, 8));

        AudioQueueBatchPlacementResult result = await PlaceAsync(
            session,
            [candidateA, inserted, candidateB],
            before.QueueRevision,
            before.Queue.CurrentEntryId!.Value,
            token);

        AudioSessionState after = session.GetState();
        Guid[] expectedOrder =
        [
            first.EntryId,
            current.EntryId,
            existingA.EntryId,
            inserted.EntryId,
            existingB.EntryId,
            untouchedBefore.EntryId,
            untouchedAfter.EntryId
        ];

        Assert.Equal(AudioQueueBatchPlacementOutcome.Placed, result.Outcome);
        Assert.Equal(1, result.AddedCount);
        Assert.Equal(2, result.MovedCount);
        Assert.False(result.CurrentWasSelected);
        Assert.Equal(before.QueueRevision + 1, result.QueueRevision);
        Assert.Equal(expectedOrder, after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(current.EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(existingA, after.Queue.Entries.Single(entry => entry.EntryId == existingA.EntryId));
        Assert.Equal(existingB, after.Queue.Entries.Single(entry => entry.EntryId == existingB.EntryId));
        Assert.DoesNotContain(after.Queue.Entries, entry => entry.EntryId == assetA || entry.EntryId == assetB);
        Assert.Single(after.Queue.Entries, entry => entry.EntryId == inserted.EntryId);
        Assert.Equal(expectedOrder, after.Queue.PlaybackOrder);
        Assert.Equal(savesBefore + 1, store.SaveCalls);
        Assert.Equal(commandRevisionBefore + 1, CommandRevision(session));
        Assert.Equal(5, store.Stored!.Revision);
        Assert.Equal(
            expectedOrder,
            store.Stored.Snapshot.Entries.Select(entry => entry.EntryId));
        Assert.Equal(
            savedProgress,
            store.Stored.Snapshot.Progress[existingA.EntryId]);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
        Assert.Equal(0, player.StopCalls);

        await using var restored = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            store);
        await restored.RestoreSavedAsync(token);
        AudioSessionState restoredState = restored.GetState();
        Assert.Equal(expectedOrder, restoredState.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(savedProgress, restoredState.Queue.Progress[existingA.EntryId]);
    }

    [Fact]
    public async Task Batch_place_keeps_playing_source_position_and_transport_unchanged()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("batch-place-playing"));
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(access, player);
        AudioQueueEntry current = Entry();
        AudioQueueEntry untouched = Entry();
        AudioQueueEntry existing = Entry();
        await session.SetQueueAsync(
            [current, untouched, existing],
            current.EntryId,
            token);
        await session.PlayAsync(token);
        player.Emit(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(17));
        AudioSessionState before = session.GetState();
        long commandRevisionBefore = CommandRevision(session);
        int openCalls = access.OpenCalls;
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        int stopCalls = player.StopCalls;

        AudioQueueEntry inserted = Entry();
        AudioQueueEntry existingCandidate = new(
            existing.Asset.AssetId,
            existing.Asset);
        AudioQueueBatchPlacementResult result = await PlaceAsync(
            session,
            [existingCandidate, inserted],
            before.QueueRevision,
            before.Queue.CurrentEntryId!.Value,
            token);

        AudioSessionState after = session.GetState();
        Assert.Equal(AudioQueueBatchPlacementOutcome.Placed, result.Outcome);
        Assert.Equal(
            [
                current.EntryId,
                existing.EntryId,
                inserted.EntryId,
                untouched.EntryId
            ],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(current.EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(TimeSpan.FromSeconds(17), after.Position);
        Assert.Equal(before.Source, after.Source);
        Assert.Equal(before.QueueRevision + 1, after.QueueRevision);
        Assert.Equal(commandRevisionBefore + 1, CommandRevision(session));
        Assert.Equal(openCalls, access.OpenCalls);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(stopCalls, player.StopCalls);
        Assert.Equal(0, player.SeekCalls);
        Assert.Equal(0, player.PauseCalls);
    }

    [Fact]
    public async Task Batch_place_skips_current_when_selected_and_orders_the_remaining_block()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("batch-place-current-selected"));
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(access, player);
        AudioQueueEntry current = Entry();
        AudioQueueEntry middle = Entry();
        Guid existingAsset = Guid.NewGuid();
        AudioQueueEntry existing = new(
            Guid.NewGuid(),
            new AudioAssetReference(existingAsset, 4));
        AudioQueueEntry tail = Entry();
        await session.SetQueueAsync(
            [current, middle, existing, tail],
            current.EntryId,
            token);
        AudioSessionState before = session.GetState();
        AudioQueueEntry currentCandidate = new(
            current.Asset.AssetId,
            current.Asset);
        AudioQueueEntry existingCandidate = new(
            existingAsset,
            new AudioAssetReference(existingAsset, 4));
        AudioQueueEntry inserted = Entry();

        AudioQueueBatchPlacementResult result = await PlaceAsync(
            session,
            [existingCandidate, currentCandidate, inserted],
            before.QueueRevision,
            before.Queue.CurrentEntryId!.Value,
            token);

        AudioSessionState after = session.GetState();
        Assert.Equal(AudioQueueBatchPlacementOutcome.Placed, result.Outcome);
        Assert.Equal(1, result.AddedCount);
        Assert.Equal(1, result.MovedCount);
        Assert.True(result.CurrentWasSelected);
        Assert.Equal(
            [
                current.EntryId,
                existing.EntryId,
                inserted.EntryId,
                middle.EntryId,
                tail.EntryId
            ],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(current.EntryId, after.Queue.CurrentEntryId);
        Assert.Single(after.Queue.Entries, entry => entry.EntryId == current.EntryId);
        Assert.Equal(before.QueueRevision + 1, after.QueueRevision);
    }
    [Fact]
    public async Task Batch_place_full_queue_rejects_mixed_addition_and_allows_pure_move()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("batch-place-full");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(access, player, store);
        AudioQueueEntry[] initial = Enumerable
            .Range(0, AudioPlaybackSession.MaximumQueueEntries)
            .Select(_ => Entry())
            .ToArray();
        await session.SetQueueAsync(initial, initial[0].EntryId, token);
        AudioSessionState before = session.GetState();
        int savesBefore = store.SaveCalls;
        long commandRevisionBefore = CommandRevision(session);
        AudioQueueEntry existingCandidate = new(
            initial[100].Asset.AssetId,
            initial[100].Asset);

        AudioQueueBatchPlacementResult rejected = await PlaceAsync(
            session,
            [existingCandidate, Entry()],
            before.QueueRevision,
            before.Queue.CurrentEntryId!.Value,
            token);

        AudioSessionState afterRejected = session.GetState();
        Assert.Equal(AudioQueueBatchPlacementOutcome.QueueFull, rejected.Outcome);
        Assert.Equal(0, rejected.AddedCount);
        Assert.Equal(0, rejected.MovedCount);
        Assert.Equal(before.QueueRevision, afterRejected.QueueRevision);
        Assert.Equal(
            initial.Select(entry => entry.EntryId),
            afterRejected.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(savesBefore, store.SaveCalls);
        Assert.Equal(commandRevisionBefore, CommandRevision(session));

        AudioQueueEntry secondExistingCandidate = new(
            initial[200].Asset.AssetId,
            initial[200].Asset);
        AudioQueueBatchPlacementResult moved = await PlaceAsync(
            session,
            [existingCandidate, secondExistingCandidate],
            before.QueueRevision,
            before.Queue.CurrentEntryId!.Value,
            token);

        AudioSessionState afterMoved = session.GetState();
        Assert.Equal(AudioQueueBatchPlacementOutcome.Placed, moved.Outcome);
        Assert.Equal(0, moved.AddedCount);
        Assert.Equal(2, moved.MovedCount);
        Assert.Equal(
            AudioPlaybackSession.MaximumQueueEntries,
            afterMoved.Queue.Entries.Count);
        Assert.Equal(
            [
                initial[0].EntryId,
                initial[100].EntryId,
                initial[200].EntryId,
                initial[1].EntryId
            ],
            afterMoved.Queue.Entries.Take(4).Select(entry => entry.EntryId));
        Assert.Equal(
            AudioPlaybackSession.MaximumQueueEntries,
            afterMoved.Queue.Entries
                .Select(entry => entry.EntryId)
                .Distinct()
                .Count());
        Assert.Equal(before.QueueRevision + 1, afterMoved.QueueRevision);
        Assert.Equal(savesBefore + 1, store.SaveCalls);
    }

    [Fact]
    public async Task Batch_place_rejects_ambiguous_identity_conflict_and_duplicate_candidates_without_mutation()
    {
        CancellationToken token = TestContext.Current.CancellationToken;

        AudioSpaceBinding ambiguousBinding = Binding("batch-place-ambiguous");
        var ambiguousStore = new MemoryStore(ambiguousBinding);
        var ambiguousAccess = new Access(ambiguousBinding);
        var ambiguousPlayer = new Player();
        await using (var ambiguousSession = new AudioPlaybackSession(
            ambiguousAccess,
            ambiguousPlayer,
            ambiguousStore))
        {
            AudioQueueEntry current = Entry();
            Guid duplicateAsset = Guid.NewGuid();
            var reference = new AudioAssetReference(duplicateAsset, 3);
            AudioQueueEntry firstDuplicate = new(Guid.NewGuid(), reference);
            AudioQueueEntry secondDuplicate = new(Guid.NewGuid(), reference);
            AudioQueueEntry other = Entry();
            await ambiguousSession.SetQueueAsync(
                [current, firstDuplicate, secondDuplicate, other],
                current.EntryId,
                token);
            AudioSessionState before = ambiguousSession.GetState();
            int savesBefore = ambiguousStore.SaveCalls;

            AudioQueueBatchPlacementResult ambiguous = await PlaceAsync(
                ambiguousSession,
                [
                    new AudioQueueEntry(duplicateAsset, reference),
                    Entry()
                ],
                before.QueueRevision,
                before.Queue.CurrentEntryId!.Value,
                token);

            Assert.Equal(
                AudioQueueBatchPlacementOutcome.Ambiguous,
                ambiguous.Outcome);
            Assert.Equal(
                before.QueueRevision,
                ambiguousSession.GetState().QueueRevision);
            Assert.Equal(
                [
                    current.EntryId,
                    firstDuplicate.EntryId,
                    secondDuplicate.EntryId,
                    other.EntryId
                ],
                ambiguousSession.GetState().Queue.Entries
                    .Select(entry => entry.EntryId));
            Assert.Equal(savesBefore, ambiguousStore.SaveCalls);
            Assert.Equal(0, ambiguousAccess.OpenCalls);
            Assert.Equal(0, ambiguousPlayer.PlayCalls);
        }

        AudioSpaceBinding conflictBinding = Binding("batch-place-conflict");
        var conflictStore = new MemoryStore(conflictBinding);
        var conflictAccess = new Access(conflictBinding);
        var conflictPlayer = new Player();
        await using (var conflictSession = new AudioPlaybackSession(
            conflictAccess,
            conflictPlayer,
            conflictStore))
        {
            AudioQueueEntry current = Entry();
            Guid collidingEntryId = Guid.NewGuid();
            AudioQueueEntry occupant = new(
                collidingEntryId,
                new AudioAssetReference(Guid.NewGuid(), 3));
            AudioQueueEntry other = Entry();
            await conflictSession.SetQueueAsync(
                [current, occupant, other],
                current.EntryId,
                token);
            AudioSessionState before = conflictSession.GetState();
            int savesBefore = conflictStore.SaveCalls;

            AudioQueueBatchPlacementResult conflict = await PlaceAsync(
                conflictSession,
                [
                    new AudioQueueEntry(
                        collidingEntryId,
                        new AudioAssetReference(collidingEntryId, 5)),
                    Entry()
                ],
                before.QueueRevision,
                before.Queue.CurrentEntryId!.Value,
                token);

            Assert.Equal(
                AudioQueueBatchPlacementOutcome.Conflict,
                conflict.Outcome);
            Assert.Equal(
                before.QueueRevision,
                conflictSession.GetState().QueueRevision);
            Assert.Equal(
                [current.EntryId, occupant.EntryId, other.EntryId],
                conflictSession.GetState().Queue.Entries
                    .Select(entry => entry.EntryId));
            Assert.Equal(savesBefore, conflictStore.SaveCalls);
        }

        AudioSpaceBinding duplicateBinding = Binding("batch-place-duplicate");
        var duplicateStore = new MemoryStore(duplicateBinding);
        await using (var duplicateSession = new AudioPlaybackSession(
            new Access(duplicateBinding),
            new Player(),
            duplicateStore))
        {
            AudioQueueEntry current = Entry();
            await duplicateSession.SetQueueAsync(
                [current, Entry()],
                current.EntryId,
                token);
            AudioSessionState before = duplicateSession.GetState();
            int savesBefore = duplicateStore.SaveCalls;
            Guid duplicateAsset = Guid.NewGuid();
            var duplicateReference = new AudioAssetReference(duplicateAsset, 3);

            AudioQueueBatchPlacementResult conflict = await PlaceAsync(
                duplicateSession,
                [
                    new AudioQueueEntry(Guid.NewGuid(), duplicateReference),
                    new AudioQueueEntry(Guid.NewGuid(), duplicateReference)
                ],
                before.QueueRevision,
                before.Queue.CurrentEntryId!.Value,
                token);

            Assert.Equal(
                AudioQueueBatchPlacementOutcome.Conflict,
                conflict.Outcome);
            Assert.Equal(
                before.QueueRevision,
                duplicateSession.GetState().QueueRevision);
            Assert.Equal(2, duplicateSession.GetState().Queue.Entries.Count);
            Assert.Equal(savesBefore, duplicateStore.SaveCalls);
        }
    }

    [Fact]
    public async Task Batch_place_rejects_shuffle_and_single_repeat_but_allows_repeat_all()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("batch-place-modes"));
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(access, player);
        AudioQueueEntry current = Entry();
        AudioQueueEntry other = Entry();
        await session.SetQueueAsync([current, other], current.EntryId, token);
        AudioQueueEntry firstCandidate = Entry();
        AudioQueueEntry secondCandidate = Entry();

        await session.SetPlaybackOptionsAsync(
            AudioRepeatMode.Off,
            shuffle: true,
            token);
        AudioSessionState shuffleState = session.GetState();
        long shuffleCommandRevision = CommandRevision(session);
        AudioQueueBatchPlacementResult shuffle = await PlaceAsync(
            session,
            [firstCandidate, secondCandidate],
            shuffleState.QueueRevision,
            shuffleState.Queue.CurrentEntryId!.Value,
            token);
        Assert.Equal(AudioQueueBatchPlacementOutcome.Unavailable, shuffle.Outcome);
        Assert.Equal(shuffleState.QueueRevision, session.GetState().QueueRevision);
        Assert.Equal(shuffleCommandRevision, CommandRevision(session));

        await session.SetPlaybackOptionsAsync(
            AudioRepeatMode.One,
            shuffle: false,
            token);
        AudioSessionState repeatOneState = session.GetState();
        AudioQueueBatchPlacementResult repeatOne = await PlaceAsync(
            session,
            [firstCandidate, secondCandidate],
            repeatOneState.QueueRevision,
            repeatOneState.Queue.CurrentEntryId!.Value,
            token);
        Assert.Equal(AudioQueueBatchPlacementOutcome.Unavailable, repeatOne.Outcome);
        Assert.Equal(repeatOneState.QueueRevision, session.GetState().QueueRevision);

        await session.SetPlaybackOptionsAsync(
            AudioRepeatMode.All,
            shuffle: false,
            token);
        AudioSessionState repeatAllState = session.GetState();
        AudioQueueBatchPlacementResult placed = await PlaceAsync(
            session,
            [firstCandidate, secondCandidate],
            repeatAllState.QueueRevision,
            repeatAllState.Queue.CurrentEntryId!.Value,
            token);
        Assert.Equal(AudioQueueBatchPlacementOutcome.Placed, placed.Outcome);
        Assert.Equal(
            [
                current.EntryId,
                firstCandidate.EntryId,
                secondCandidate.EntryId,
                other.EntryId
            ],
            session.GetState().Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PlayCalls);
        Assert.Equal(0, player.StopCalls);
    }
    [Fact]
    public async Task Batch_place_rejects_old_revision_wrong_current_and_caller_cancellation_atomically()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("batch-place-stale");
        var store = new MemoryStore(binding);
        await using var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            store);
        AudioQueueEntry first = Entry();
        AudioQueueEntry second = Entry();
        AudioQueueEntry third = Entry();
        await session.SetQueueAsync([first, second, third], first.EntryId, token);
        AudioSessionState initial = session.GetState();
        await session.SelectAsync(second.EntryId, play: false, token);
        AudioSessionState selected = session.GetState();
        int savesBefore = store.SaveCalls;
        long commandRevisionBefore = CommandRevision(session);
        AudioQueueEntry[] batch = [Entry(), Entry()];

        AudioQueueBatchPlacementResult oldRevision = await session
            .PlaceBatchAfterCurrentIfAsync(
                batch,
                initial.QueueRevision,
                initial.Queue.CurrentEntryId!.Value,
                () => true,
                token);
        Assert.Equal(AudioQueueBatchPlacementOutcome.Superseded, oldRevision.Outcome);
        Assert.Equal(selected.QueueRevision, session.GetState().QueueRevision);
        Assert.Equal(selected.Queue.CurrentEntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(savesBefore, store.SaveCalls);
        Assert.Equal(commandRevisionBefore, CommandRevision(session));

        AudioQueueBatchPlacementResult wrongCurrent = await session
            .PlaceBatchAfterCurrentIfAsync(
                batch,
                selected.QueueRevision,
                first.EntryId,
                () => true,
                token);
        Assert.Equal(AudioQueueBatchPlacementOutcome.Superseded, wrongCurrent.Outcome);
        Assert.Equal(selected.QueueRevision, session.GetState().QueueRevision);
        Assert.Equal(selected.Queue.CurrentEntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(savesBefore, store.SaveCalls);
        Assert.Equal(commandRevisionBefore, CommandRevision(session));

        AudioQueueBatchPlacementResult callerStale = await session
            .PlaceBatchAfterCurrentIfAsync(
                batch,
                selected.QueueRevision,
                selected.Queue.CurrentEntryId!.Value,
                () => false,
                token);
        Assert.Equal(AudioQueueBatchPlacementOutcome.Superseded, callerStale.Outcome);
        Assert.Equal(selected.QueueRevision, session.GetState().QueueRevision);
        Assert.Equal(savesBefore, store.SaveCalls);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            session.PlaceBatchAfterCurrentIfAsync(
                batch,
                selected.QueueRevision,
                selected.Queue.CurrentEntryId!.Value,
                () => true,
                cancellation.Token));
        Assert.Equal(selected.QueueRevision, session.GetState().QueueRevision);
        Assert.Equal(selected.Queue.CurrentEntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(savesBefore, store.SaveCalls);
    }

    [Fact]
    public async Task Batch_place_rechecks_caller_currentness_after_serial_command_wait()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("batch-place-gate-stale");
        var store = new MemoryStore(binding);
        await using var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            store);
        AudioQueueEntry current = Entry();
        AudioQueueEntry other = Entry();
        await session.SetQueueAsync([current, other], current.EntryId, token);
        AudioSessionState before = session.GetState();
        int savesBefore = store.SaveCalls;
        long commandRevisionBefore = CommandRevision(session);

        var saveStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSave = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        store.SaveHook = async (expectedRevision, snapshot, cancellationToken) =>
        {
            saveStarted.TrySetResult();
            await releaseSave.Task.WaitAsync(cancellationToken);
            long actual = store.Stored?.Revision ?? 0;
            if (actual != expectedRevision)
            {
                return new AudioStateSaveResult(
                    AudioStateSaveStatus.VersionConflict,
                    actual);
            }
            store.Stored = new AudioStoredSession(actual + 1, snapshot);
            return new AudioStateSaveResult(
                AudioStateSaveStatus.Saved,
                actual + 1);
        };

        Task flush = session.FlushAsync(token);
        await saveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        bool currentCaller = true;
        int checks = 0;
        var firstCheck = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        bool StillCurrent()
        {
            if (Interlocked.Increment(ref checks) == 1)
            {
                firstCheck.TrySetResult();
            }
            return currentCaller;
        }

        Task<AudioQueueBatchPlacementResult> placement = session
            .PlaceBatchAfterCurrentIfAsync(
                [Entry(), Entry()],
                before.QueueRevision,
                before.Queue.CurrentEntryId!.Value,
                StillCurrent,
                token);
        await firstCheck.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.False(placement.IsCompleted);
        currentCaller = false;
        releaseSave.TrySetResult();
        await flush.WaitAsync(TimeSpan.FromSeconds(5), token);
        AudioQueueBatchPlacementResult result =
            await placement.WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.Equal(AudioQueueBatchPlacementOutcome.Superseded, result.Outcome);
        AudioSessionState after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            [current.EntryId, other.EntryId],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(current.EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(savesBefore + 1, store.SaveCalls);
        Assert.Equal(commandRevisionBefore, CommandRevision(session));
    }

    [Fact]
    public async Task Batch_place_rejects_empty_queue_and_short_selection_without_side_effects()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("batch-place-empty");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(access, player, store);

        AudioQueueBatchPlacementResult empty = await PlaceAsync(
            session,
            [Entry(), Entry()],
            0,
            Guid.Empty,
            token);
        AudioQueueBatchPlacementResult shortSelection = await PlaceAsync(
            session,
            [Entry()],
            0,
            Guid.Empty,
            token);

        Assert.Equal(AudioQueueBatchPlacementOutcome.Invalid, empty.Outcome);
        Assert.Equal(AudioQueueBatchPlacementOutcome.Invalid, shortSelection.Outcome);
        Assert.Empty(session.GetState().Queue.Entries);
        Assert.Null(session.GetState().Queue.CurrentEntryId);
        Assert.Equal(0, store.SaveCalls);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }
    [Fact]
    public async Task Batch_place_final_currentness_callback_cancellation_preserves_queue_revision_and_position()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        var access = new Access(Binding("batch-place-final-cancel"));
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        AudioQueueEntry current = Entry();
        AudioQueueEntry other = Entry();
        await session.SetQueueAsync([current, other], current.EntryId, token);
        await session.PlayAsync(token);
        player.Emit(AudioPlaybackState.Playing, TimeSpan.FromSeconds(17));
        AudioSessionState before = session.GetState();
        long commandRevisionBefore = CommandRevision(session);
        using var cancellation =
            CancellationTokenSource.CreateLinkedTokenSource(token);
        int checks = 0;
        bool StillCurrent()
        {
            if (Interlocked.Increment(ref checks) == 3)
            {
                cancellation.Cancel();
            }
            return true;
        }

        AudioQueueBatchPlacementResult result = await session
            .PlaceBatchAfterCurrentIfAsync(
                [Entry(), Entry()],
                before.QueueRevision,
                before.Queue.CurrentEntryId!.Value,
                StillCurrent,
                cancellation.Token)
            .WaitAsync(TimeSpan.FromSeconds(5), token);

        AudioSessionState after = session.GetState();
        Assert.Equal(3, checks);
        Assert.Equal(AudioQueueBatchPlacementOutcome.Superseded, result.Outcome);
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            [current.EntryId, other.EntryId],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(current.EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(TimeSpan.FromSeconds(17), after.Position);
        Assert.Equal(before.Source, after.Source);
        Assert.Equal(commandRevisionBefore, CommandRevision(session));
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
        Assert.Equal(0, player.PauseCalls);
        Assert.Equal(0, player.SeekCalls);
        Assert.Equal(0, player.VolumeCalls);
    }

    [Fact]
    public async Task Batch_place_final_currentness_callback_close_preserves_old_order_and_close_saves_separately()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("batch-place-final-close");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session =
            new AudioPlaybackSession(access, player, store);
        AudioQueueEntry current = Entry();
        AudioQueueEntry other = Entry();
        await session.SetQueueAsync([current, other], current.EntryId, token);
        int failures = 0;
        store.SaveHook = (expectedRevision, snapshot, cancellationToken) =>
        {
            _ = expectedRevision;
            _ = snapshot;
            _ = cancellationToken;
            if (Interlocked.Increment(ref failures) == 1)
            {
                return Task.FromException<AudioStateSaveResult>(
                    new IOException("fixture.batch_place_pre_close_dirty"));
            }
            throw new InvalidOperationException("fixture.unexpected_save_hook");
        };
        await session.SetPlaybackOptionsAsync(
            AudioRepeatMode.All,
            shuffle: false,
            token);
        store.SaveHook = null;
        AudioSessionState before = session.GetState();
        int savesBefore = store.SaveCalls;
        long storedRevisionBefore = store.Stored!.Revision;
        long commandRevisionBefore = CommandRevision(session);
        Task? closing = null;
        int checks = 0;
        bool StillCurrent()
        {
            if (Interlocked.Increment(ref checks) == 3)
            {
                closing = session.CloseAsync(CancellationToken.None);
            }
            return true;
        }

        AudioQueueBatchPlacementResult result = await session
            .PlaceBatchAfterCurrentIfAsync(
                [Entry(), Entry()],
                before.QueueRevision,
                before.Queue.CurrentEntryId!.Value,
                StillCurrent,
                token)
            .WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.NotNull(closing);
        await closing!.WaitAsync(TimeSpan.FromSeconds(5), token);

        AudioSessionState after = session.GetState();
        Assert.Equal(3, checks);
        Assert.Equal(AudioQueueBatchPlacementOutcome.Superseded, result.Outcome);
        Assert.Equal(0, result.AddedCount);
        Assert.Equal(0, result.MovedCount);
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            [current.EntryId, other.EntryId],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(current.EntryId, after.Queue.CurrentEntryId);
        Assert.True(after.IsClosed);
        Assert.Equal(commandRevisionBefore, CommandRevision(session));
        Assert.Equal(savesBefore + 1, store.SaveCalls);
        Assert.Equal(storedRevisionBefore + 1, store.Stored!.Revision);
        Assert.Equal(
            [current.EntryId, other.EntryId],
            store.Stored.Snapshot.Entries.Select(entry => entry.EntryId));
        Assert.Equal(AudioRepeatMode.All, store.Stored.Snapshot.RepeatMode);
    }
    private static Task<AudioQueueBatchPlacementResult> PlaceAsync(
        AudioPlaybackSession session,
        IReadOnlyList<AudioQueueEntry> entries,
        long expectedQueueRevision,
        Guid expectedCurrentEntryId,
        CancellationToken cancellationToken) =>
        session.PlaceBatchAfterCurrentIfAsync(
                entries,
                expectedQueueRevision,
                expectedCurrentEntryId,
                () => true,
                cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

    private static long CommandRevision(AudioPlaybackSession session)
    {
        FieldInfo field = typeof(AudioPlaybackSession).GetField(
            "_commandRevision",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (long)field.GetValue(session)!;
    }

    private static AudioQueueEntry Entry(
        Guid? entryId = null,
        Guid? assetId = null,
        long version = 3)
    {
        Guid asset = assetId ?? Guid.NewGuid();
        return new AudioQueueEntry(
            entryId ?? asset,
            new AudioAssetReference(asset, version));
    }

    private static AudioSpaceBinding Binding(string name) => new(
        WriterSessionReference.ForLegacy(
            new LegacyOwnerInstanceId(Guid.NewGuid()),
            Guid.NewGuid(),
            Guid.NewGuid()),
        new RootIdentity(1, "00000000000000000000000000000001"),
        Path.Combine(AppContext.BaseDirectory, name + ".db"),
        Path.Combine(AppContext.BaseDirectory, name + "-library"));

    private sealed class MemoryStore(AudioSpaceBinding binding)
        : IAudioQueueProgressStore
    {
        public AudioSpaceBinding Binding => binding;
        public AudioStoredSession? Stored { get; set; }
        public int LoadCalls { get; private set; }
        public int SaveCalls { get; private set; }
        public Func<
            long,
            AudioPersistentSnapshot,
            CancellationToken,
            Task<AudioStateSaveResult>>? SaveHook { get; set; }

        public Task<AudioStoredSession?> LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LoadCalls++;
            return Task.FromResult(Stored);
        }

        public Task<AudioStateSaveResult> SaveAsync(
            long expectedRevision,
            AudioPersistentSnapshot snapshot,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SaveCalls++;
            if (SaveHook is not null)
            {
                return SaveHook(
                    expectedRevision,
                    snapshot,
                    cancellationToken);
            }
            long actual = Stored?.Revision ?? 0;
            if (actual != expectedRevision)
            {
                return Task.FromResult(new AudioStateSaveResult(
                    AudioStateSaveStatus.VersionConflict,
                    actual));
            }
            Stored = new AudioStoredSession(actual + 1, snapshot);
            return Task.FromResult(new AudioStateSaveResult(
                AudioStateSaveStatus.Saved,
                actual + 1));
        }
    }

    private sealed class Access(AudioSpaceBinding binding)
        : IAudioSourceAccess
    {
        public AudioSpaceBinding Binding => binding;
        public int OpenCalls { get; private set; }
        public List<Lease> Leases { get; } = [];

        public Task<IAudioSourceLease> OpenAsync(
            AudioAssetReference asset,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OpenCalls++;
            var lease = new Lease(
                binding,
                new AudioSourceVersion(
                    asset.AssetId,
                    asset.ExpectedMetadataVersion,
                    new string('A', 64),
                    8));
            Leases.Add(lease);
            return Task.FromResult<IAudioSourceLease>(lease);
        }
    }

    private sealed class Lease(
        AudioSpaceBinding binding,
        AudioSourceVersion version) : IAudioSourceLease
    {
        public AudioSpaceBinding Binding { get; } = binding;
        public AudioSourceVersion Version { get; } = version;
        public Stream Content { get; } =
            new MemoryStream(new byte[8], writable: false);
        public string? ContentType => null;
        public bool Disposed { get; private set; }

        public async ValueTask DisposeAsync()
        {
            await Content.DisposeAsync();
            Disposed = true;
        }
    }
    private sealed class Player
        : IAudioPlaybackAdapter,
          IAudioPlaybackVolumeAdapter,
          IAudioPlaybackRateAdapter
    {
        public event Action<AudioPlaybackObservation>? PlaybackChanged;
        public int PrepareCalls { get; private set; }
        public int PlayCalls { get; private set; }
        public int PauseCalls { get; private set; }
        public int SeekCalls { get; private set; }
        public int StopCalls { get; private set; }
        public int VolumeCalls { get; private set; }
        public int PlaybackRateCalls { get; private set; }
        public TimeSpan Duration { get; init; } = TimeSpan.FromSeconds(60);
        public double PlaybackRate { get; set; } =
            AudioPlaybackRateOptions.Default;
        private Guid _playbackId;
        private TimeSpan _position;

        public Task<AudioPlaybackObservation> PrepareAsync(
            Guid playbackId,
            IAudioSourceLease source,
            TimeSpan? resumePosition,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = source;
            PrepareCalls++;
            _playbackId = playbackId;
            _position = resumePosition ?? TimeSpan.Zero;
            return Task.FromResult(new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Paused,
                _position,
                Duration,
                PlaybackRate: PlaybackRate));
        }

        public Task<AudioPlaybackObservation> PlayAsync(
            Guid playbackId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlayCalls++;
            _playbackId = playbackId;
            return Task.FromResult(new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Playing,
                _position,
                Duration,
                PlaybackRate: PlaybackRate));
        }

        public Task<AudioPlaybackObservation> PauseAsync(
            Guid playbackId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PauseCalls++;
            return Task.FromResult(new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Paused,
                _position,
                Duration,
                PlaybackRate: PlaybackRate));
        }

        public Task<AudioPlaybackObservation> SeekAsync(
            Guid playbackId,
            TimeSpan position,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SeekCalls++;
            _position = position;
            return Task.FromResult(new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Paused,
                position,
                Duration,
                PlaybackRate: PlaybackRate));
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            StopCalls++;
            return Task.CompletedTask;
        }

        public Task<AudioPlaybackSettings> SetVolumeAsync(
            double volume,
            bool isMuted,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            VolumeCalls++;
            return Task.FromResult(
                new AudioPlaybackSettings(volume, isMuted));
        }

        public Task<AudioPlaybackRateSettings> SetPlaybackRateAsync(
            Guid playbackId,
            double rate,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = playbackId;
            PlaybackRateCalls++;
            PlaybackRate = rate;
            return Task.FromResult(
                new AudioPlaybackRateSettings(rate));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public void Emit(AudioPlaybackState state, TimeSpan position)
        {
            _position = position;
            PlaybackChanged?.Invoke(new AudioPlaybackObservation(
                _playbackId,
                state,
                position,
                Duration,
                PlaybackRate: PlaybackRate));
        }
    }
}