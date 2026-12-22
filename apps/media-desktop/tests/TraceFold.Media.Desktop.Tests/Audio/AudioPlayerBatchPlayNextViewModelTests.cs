using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Audio;

/// <summary>
/// Pure Desktop ViewModel/session seam with supplied dispatcher, source lease,
/// playback adapter and in-memory store. No real MediaPlayer, file, database,
/// codec, GUI or audio output is exercised.
/// </summary>
public sealed class AudioPlayerBatchPlayNextViewModelTests
{
    [Fact]
    public async Task Place_library_selection_uses_display_order_and_keeps_identity_and_playback()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("vm-batch-place-order");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            access,
            player,
            store);
        LibraryAssetDto current = Card("Current", 1101);
        LibraryAssetDto untouched = Card("Untouched", 1102);
        LibraryAssetDto second = Card("Second", 1103);
        LibraryAssetDto inserted = Card("Inserted", 1104);
        LibraryAssetDto first = Card("First", 1105);
        AudioQueueEntry currentEntry = QueueEntry(current, Guid.NewGuid());
        AudioQueueEntry untouchedEntry = QueueEntry(untouched, Guid.NewGuid());
        AudioQueueEntry firstEntry = QueueEntry(first, Guid.NewGuid());
        AudioQueueEntry secondEntry = QueueEntry(second, Guid.NewGuid());
        await session.SetQueueAsync(
            [currentEntry, untouchedEntry, firstEntry, secondEntry],
            currentEntry.EntryId,
            token);

        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(token);
        viewModel.UpdateLibrarySelection(
            null,
            [current, untouched, second, inserted, first]);
        await session.PlayAsync(token);
        player.Emit(AudioPlaybackState.Playing, TimeSpan.FromSeconds(17));
        await viewModel.DrainTransportPresentationAsync(token);
        AudioSessionState before = session.GetState();
        int openCalls = access.OpenCalls;
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        int stopCalls = player.StopCalls;

        AudioLibraryBatchPlayNextResult? result = await PlaceAsync(
            viewModel,
            [
                Selection(first, 4),
                Selection(second, 2),
                Selection(inserted, 3)
            ],
            token);

        AudioSessionState after = session.GetState();
        AudioLibraryBatchPlayNextResult placed =
            Assert.IsType<AudioLibraryBatchPlayNextResult>(result);
        Assert.Equal(AudioLibraryBatchPlayNextKind.Placed, placed.Kind);
        Assert.Equal(1, placed.AddedCount);
        Assert.Equal(2, placed.MovedCount);
        Assert.False(placed.CurrentWasSelected);
        Assert.Equal(before.QueueRevision + 1, placed.QueueRevision);
        Assert.Equal(
            [
                currentEntry.EntryId,
                secondEntry.EntryId,
                inserted.Id,
                firstEntry.EntryId,
                untouchedEntry.EntryId
            ],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(secondEntry, after.Queue.Entries.Single(entry => entry.EntryId == secondEntry.EntryId));
        Assert.Equal(firstEntry, after.Queue.Entries.Single(entry => entry.EntryId == firstEntry.EntryId));
        Assert.Equal(currentEntry.EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(TimeSpan.FromSeconds(17), after.Position);
        Assert.Equal(before.Source, after.Source);
        Assert.Equal(openCalls, access.OpenCalls);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(stopCalls, player.StopCalls);
        Assert.Equal(0, player.PauseCalls);
        Assert.Equal(0, player.SeekCalls);
        Assert.Equal(0, player.VolumeCalls);
        Assert.Equal(
            after.Queue.Entries.Select(entry => entry.EntryId),
            viewModel.QueueRows.Select(row => row.EntryId));
    }

    [Fact]
    public async Task Place_library_selection_already_in_place_is_noop_without_revision_or_save()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("vm-batch-place-noop");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            access,
            player,
            store);
        LibraryAssetDto current = Card("Current", 1201);
        LibraryAssetDto first = Card("First", 1202);
        LibraryAssetDto second = Card("Second", 1203);
        LibraryAssetDto tail = Card("Tail", 1204);
        AudioQueueEntry currentEntry = QueueEntry(current, Guid.NewGuid());
        AudioQueueEntry firstEntry = QueueEntry(first, Guid.NewGuid());
        AudioQueueEntry secondEntry = QueueEntry(second, Guid.NewGuid());
        AudioQueueEntry tailEntry = QueueEntry(tail, Guid.NewGuid());
        await session.SetQueueAsync(
            [currentEntry, firstEntry, secondEntry, tailEntry],
            currentEntry.EntryId,
            token);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(token);
        viewModel.UpdateLibrarySelection(
            null,
            [current, first, second, tail]);
        AudioSessionState before = session.GetState();
        int savesBefore = store.SaveCalls;

        AudioLibraryBatchPlayNextResult? result = await PlaceAsync(
            viewModel,
            [
                Selection(current, 0),
                Selection(first, 1),
                Selection(second, 2)
            ],
            token);

        AudioSessionState after = session.GetState();
        AudioLibraryBatchPlayNextResult noChange =
            Assert.IsType<AudioLibraryBatchPlayNextResult>(result);
        Assert.Equal(
            AudioLibraryBatchPlayNextKind.AlreadyPlaced,
            noChange.Kind);
        Assert.Equal(0, noChange.AddedCount);
        Assert.Equal(0, noChange.MovedCount);
        Assert.True(noChange.CurrentWasSelected);
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(before.QueueRevision, noChange.QueueRevision);
        Assert.Equal(
            [
                currentEntry.EntryId,
                firstEntry.EntryId,
                secondEntry.EntryId,
                tailEntry.EntryId
            ],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(savesBefore, store.SaveCalls);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
        Assert.Equal(0, player.StopCalls);
    }
    [Fact]
    public async Task Place_library_selection_rejects_inactive_missing_version_and_single_items()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("vm-batch-place-eligibility");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            access,
            player,
            store);
        LibraryAssetDto current = Card("Current", 1301);
        LibraryAssetDto active = Card("Active", 1302);
        LibraryAssetDto archived = Card(
            "Archived",
            1303,
            lifecycle: LibraryLifecycleState.Archived);
        LibraryAssetDto missing = Card(
            "Missing",
            1304,
            availability: LibraryAssetAvailability.ConfirmedMissing);
        LibraryAssetDto other = Card("Other", 1305);
        AudioQueueEntry currentEntry = QueueEntry(current, Guid.NewGuid());
        AudioQueueEntry otherEntry = QueueEntry(other, Guid.NewGuid());
        await session.SetQueueAsync(
            [currentEntry, otherEntry],
            currentEntry.EntryId,
            token);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(token);
        viewModel.UpdateLibrarySelection(
            null,
            [current, active, archived, missing, other]);
        AudioSessionState before = session.GetState();
        int savesBefore = store.SaveCalls;

        AudioLibraryBatchPlayNextResult? inactive = await PlaceAsync(
            viewModel,
            [Selection(archived, 2), Selection(active, 1)],
            token);
        AudioLibraryBatchPlayNextResult? unavailable = await PlaceAsync(
            viewModel,
            [Selection(missing, 3), Selection(active, 1)],
            token);
        AudioLibraryBatchPlayNextResult? changedVersion = await PlaceAsync(
            viewModel,
            [
                new LibrarySelectionEntry(
                    active.Id,
                    active.MetadataVersion + 1,
                    1),
                Selection(other, 4)
            ],
            token);
        AudioLibraryBatchPlayNextResult? single = await PlaceAsync(
            viewModel,
            [Selection(active, 1)],
            token);

        Assert.Equal(
            AudioLibraryBatchPlayNextKind.Unavailable,
            Assert.IsType<AudioLibraryBatchPlayNextResult>(inactive).Kind);
        Assert.Equal(
            AudioLibraryBatchPlayNextKind.Unavailable,
            Assert.IsType<AudioLibraryBatchPlayNextResult>(unavailable).Kind);
        Assert.Equal(
            AudioLibraryBatchPlayNextKind.Unavailable,
            Assert.IsType<AudioLibraryBatchPlayNextResult>(changedVersion).Kind);
        Assert.Equal(
            AudioLibraryBatchPlayNextKind.Unavailable,
            Assert.IsType<AudioLibraryBatchPlayNextResult>(single).Kind);
        AudioSessionState after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            [currentEntry.EntryId, otherEntry.EntryId],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(savesBefore, store.SaveCalls);
        Assert.False(viewModel.IsBusy);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public async Task Place_library_selection_honors_shuffle_repeat_and_empty_queue_eligibility()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("vm-batch-place-modes");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            access,
            player,
            store);
        LibraryAssetDto current = Card("Current", 1401);
        LibraryAssetDto other = Card("Other", 1402);
        LibraryAssetDto first = Card("First", 1403);
        LibraryAssetDto second = Card("Second", 1404);
        AudioQueueEntry currentEntry = QueueEntry(current, Guid.NewGuid());
        AudioQueueEntry otherEntry = QueueEntry(other, Guid.NewGuid());
        await session.SetQueueAsync(
            [currentEntry, otherEntry],
            currentEntry.EntryId,
            token);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(token);
        viewModel.UpdateLibrarySelection(
            null,
            [current, other, first, second]);

        await session.SetPlaybackOptionsAsync(
            AudioRepeatMode.Off,
            shuffle: true,
            token);
        AudioSessionState shuffled = session.GetState();
        AudioLibraryBatchPlayNextResult? shuffleResult = await PlaceAsync(
            viewModel,
            [Selection(first, 2), Selection(second, 3)],
            token);
        Assert.Equal(
            AudioLibraryBatchPlayNextKind.Unavailable,
            Assert.IsType<AudioLibraryBatchPlayNextResult>(shuffleResult).Kind);
        Assert.Equal(shuffled.QueueRevision, session.GetState().QueueRevision);

        await session.SetPlaybackOptionsAsync(
            AudioRepeatMode.One,
            shuffle: false,
            token);
        AudioSessionState repeatOne = session.GetState();
        AudioLibraryBatchPlayNextResult? repeatOneResult = await PlaceAsync(
            viewModel,
            [Selection(first, 2), Selection(second, 3)],
            token);
        Assert.Equal(
            AudioLibraryBatchPlayNextKind.Unavailable,
            Assert.IsType<AudioLibraryBatchPlayNextResult>(repeatOneResult).Kind);
        Assert.Equal(repeatOne.QueueRevision, session.GetState().QueueRevision);

        await session.SetPlaybackOptionsAsync(
            AudioRepeatMode.All,
            shuffle: false,
            token);
        AudioLibraryBatchPlayNextResult? placed = await PlaceAsync(
            viewModel,
            [Selection(first, 2), Selection(second, 3)],
            token);
        AudioLibraryBatchPlayNextResult placedResult =
            Assert.IsType<AudioLibraryBatchPlayNextResult>(placed);
        Assert.Equal(AudioLibraryBatchPlayNextKind.Placed, placedResult.Kind);
        Assert.Equal(
            [
                currentEntry.EntryId,
                first.Id,
                second.Id,
                otherEntry.EntryId
            ],
            session.GetState().Queue.Entries.Select(entry => entry.EntryId));

        AudioSpaceBinding emptyBinding = Binding("vm-batch-place-empty");
        await using var emptySession = new AudioPlaybackSession(
            new Access(emptyBinding),
            new Player(),
            new MemoryStore(emptyBinding));
        var emptyViewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(emptySession));
        await emptyViewModel.InitializeAsync(token);
        emptyViewModel.UpdateLibrarySelection(null, [first, second]);
        AudioLibraryBatchPlayNextResult? empty = await PlaceAsync(
            emptyViewModel,
            [Selection(first, 0), Selection(second, 1)],
            token);
        Assert.Equal(
            AudioLibraryBatchPlayNextKind.Unavailable,
            Assert.IsType<AudioLibraryBatchPlayNextResult>(empty).Kind);
        Assert.Empty(emptySession.GetState().Queue.Entries);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }
    [Fact]
    public async Task Place_library_selection_maps_ambiguous_and_identity_conflict_without_mutation()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        AudioSpaceBinding ambiguousBinding = Binding("vm-batch-place-ambiguous");
        var ambiguousStore = new MemoryStore(ambiguousBinding);
        await using (var ambiguousSession = new AudioPlaybackSession(
            new Access(ambiguousBinding),
            new Player(),
            ambiguousStore))
        {
            LibraryAssetDto current = Card("Current", 1501);
            LibraryAssetDto duplicated = Card("Duplicated", 1502);
            LibraryAssetDto other = Card("Other", 1503);
            AudioQueueEntry currentEntry = QueueEntry(current, Guid.NewGuid());
            AudioQueueEntry firstDuplicate = QueueEntry(duplicated, Guid.NewGuid());
            AudioQueueEntry secondDuplicate = QueueEntry(duplicated, Guid.NewGuid());
            AudioQueueEntry otherEntry = QueueEntry(other, Guid.NewGuid());
            await ambiguousSession.SetQueueAsync(
                [currentEntry, firstDuplicate, secondDuplicate, otherEntry],
                currentEntry.EntryId,
                token);
            var viewModel = new AudioPlayerViewModel(
                new ImmediateDispatcher(),
                UiStringTestData.Library(),
                new Provider(ambiguousSession));
            await viewModel.InitializeAsync(token);
            viewModel.UpdateLibrarySelection(
                null,
                [current, duplicated, other]);
            AudioSessionState before = ambiguousSession.GetState();
            int savesBefore = ambiguousStore.SaveCalls;

            AudioLibraryBatchPlayNextResult? result = await PlaceAsync(
                viewModel,
                [Selection(other, 2), Selection(duplicated, 1)],
                token);

            Assert.Equal(
                AudioLibraryBatchPlayNextKind.Ambiguous,
                Assert.IsType<AudioLibraryBatchPlayNextResult>(result).Kind);
            Assert.Equal(
                before.QueueRevision,
                ambiguousSession.GetState().QueueRevision);
            Assert.Equal(
                [
                    currentEntry.EntryId,
                    firstDuplicate.EntryId,
                    secondDuplicate.EntryId,
                    otherEntry.EntryId
                ],
                ambiguousSession.GetState().Queue.Entries
                    .Select(entry => entry.EntryId));
            Assert.Equal(savesBefore, ambiguousStore.SaveCalls);
        }

        AudioSpaceBinding conflictBinding = Binding("vm-batch-place-conflict");
        var conflictStore = new MemoryStore(conflictBinding);
        await using (var conflictSession = new AudioPlaybackSession(
            new Access(conflictBinding),
            new Player(),
            conflictStore))
        {
            LibraryAssetDto current = Card("Current", 1511);
            LibraryAssetDto colliding = Card("Colliding", 1512);
            LibraryAssetDto second = Card("Second", 1513);
            AudioQueueEntry currentEntry = QueueEntry(current, Guid.NewGuid());
            AudioQueueEntry occupant = new(
                colliding.Id,
                new AudioAssetReference(Guid.NewGuid(), 1));
            await conflictSession.SetQueueAsync(
                [currentEntry, occupant],
                currentEntry.EntryId,
                token);
            var viewModel = new AudioPlayerViewModel(
                new ImmediateDispatcher(),
                UiStringTestData.Library(),
                new Provider(conflictSession));
            await viewModel.InitializeAsync(token);
            viewModel.UpdateLibrarySelection(
                null,
                [current, colliding, second]);
            AudioSessionState before = conflictSession.GetState();
            int savesBefore = conflictStore.SaveCalls;

            AudioLibraryBatchPlayNextResult? result = await PlaceAsync(
                viewModel,
                [Selection(colliding, 1), Selection(second, 2)],
                token);

            Assert.Equal(
                AudioLibraryBatchPlayNextKind.Conflict,
                Assert.IsType<AudioLibraryBatchPlayNextResult>(result).Kind);
            Assert.Equal(
                before.QueueRevision,
                conflictSession.GetState().QueueRevision);
            Assert.Equal(
                [currentEntry.EntryId, occupant.EntryId],
                conflictSession.GetState().Queue.Entries
                    .Select(entry => entry.EntryId));
            Assert.Equal(savesBefore, conflictStore.SaveCalls);
        }
    }

    [Fact]
    public async Task Place_library_selection_maps_full_queue_without_mutation_or_save()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("vm-batch-place-full");
        var store = new MemoryStore(binding);
        await using var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            store);
        AudioQueueEntry[] initial = Enumerable
            .Range(0, AudioPlaybackSession.MaximumQueueEntries)
            .Select(_ => Entry())
            .ToArray();
        await session.SetQueueAsync(initial, initial[0].EntryId, token);
        LibraryAssetDto first = Card("First", 1601);
        LibraryAssetDto second = Card("Second", 1602);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(token);
        viewModel.UpdateLibrarySelection(null, [first, second]);
        AudioSessionState before = session.GetState();
        int savesBefore = store.SaveCalls;

        AudioLibraryBatchPlayNextResult? result = await PlaceAsync(
            viewModel,
            [Selection(first, 0), Selection(second, 1)],
            token);

        Assert.Equal(
            AudioLibraryBatchPlayNextKind.QueueFull,
            Assert.IsType<AudioLibraryBatchPlayNextResult>(result).Kind);
        AudioSessionState after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            initial.Select(entry => entry.EntryId),
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(savesBefore, store.SaveCalls);
    }
    [Fact]
    public async Task Place_library_selection_rejects_busy_and_library_activity_after_capture_without_write()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("vm-batch-place-stale");
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            access,
            player,
            store: null);
        LibraryAssetDto current = Card("Current", 1701);
        LibraryAssetDto first = Card("First", 1702);
        LibraryAssetDto second = Card("Second", 1703);
        LibraryAssetDto other = Card("Other", 1704);
        AudioQueueEntry currentEntry = QueueEntry(current, Guid.NewGuid());
        AudioQueueEntry otherEntry = QueueEntry(other, Guid.NewGuid());
        await session.SetQueueAsync(
            [currentEntry, otherEntry],
            currentEntry.EntryId,
            token);
        var provider = new BlockingProvider(session);
        var notifier = new LibraryActivityNotifier();
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            provider,
            libraryActivityNotifier: notifier);
        viewModel.UpdateLibrarySelection(
            null,
            [current, first, second, other]);
        AudioSessionState before = session.GetState();
        LibrarySelectionEntry[] selection =
        [
            Selection(first, 1),
            Selection(second, 2)
        ];

        Task<AudioLibraryBatchPlayNextResult?> pending =
            viewModel.PlaceLibrarySelectionAfterCurrentAsync(
                selection,
                () => true,
                token);
        await provider.Started.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        AudioLibraryBatchPlayNextResult? busy = await PlaceAsync(
            viewModel,
            selection,
            token);
        Assert.Equal(
            AudioLibraryBatchPlayNextKind.Unavailable,
            Assert.IsType<AudioLibraryBatchPlayNextResult>(busy).Kind);

        LibraryAssetDto replacement = Card("Replacement", 1705);
        viewModel.UpdateLibrarySelection(
            null,
            [current, replacement, second, other]);
        notifier.Publish(
            LibraryActivityKind.SingleMetadataChanged,
            [second.Id]);
        provider.Release();
        AudioLibraryBatchPlayNextResult? stale = await pending.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);

        Assert.Null(stale);
        AudioSessionState after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            [currentEntry.EntryId, otherEntry.EntryId],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(currentEntry.EntryId, after.Queue.CurrentEntryId);
        Assert.False(viewModel.IsBusy);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
        Assert.Equal(0, player.StopCalls);
    }

    [Fact]
    public async Task Place_library_selection_false_caller_currentness_returns_null_without_write()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("vm-batch-place-stale-callback");
        var store = new MemoryStore(binding);
        await using var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            store);
        LibraryAssetDto current = Card("Current", 1801);
        LibraryAssetDto first = Card("First", 1802);
        LibraryAssetDto second = Card("Second", 1803);
        AudioQueueEntry currentEntry = QueueEntry(current, Guid.NewGuid());
        AudioQueueEntry otherEntry = Entry();
        await session.SetQueueAsync(
            [currentEntry, otherEntry],
            currentEntry.EntryId,
            token);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(token);
        viewModel.UpdateLibrarySelection(null, [current, first, second]);
        AudioSessionState before = session.GetState();
        int savesBefore = store.SaveCalls;

        AudioLibraryBatchPlayNextResult? result = await viewModel
            .PlaceLibrarySelectionAfterCurrentAsync(
                [Selection(first, 1), Selection(second, 2)],
                () => false,
                token)
            .WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.Null(result);
        AudioSessionState after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            [currentEntry.EntryId, otherEntry.EntryId],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(savesBefore, store.SaveCalls);
    }
    [Fact]
    public async Task Place_library_selection_distinguishes_same_display_name_by_asset_id()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding("vm-batch-place-same-name");
        var store = new MemoryStore(binding);
        var access = new Access(binding);
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            access,
            player,
            store);
        LibraryAssetDto current = Card("Current", 1900);
        LibraryAssetDto first = Card("Same Horizon", 1901);
        LibraryAssetDto second = Card("Same Horizon", 1902);
        AudioQueueEntry currentEntry = QueueEntry(current, Guid.NewGuid());
        AudioQueueEntry firstEntry = QueueEntry(first, Guid.NewGuid());
        await session.SetQueueAsync(
            [currentEntry, firstEntry],
            currentEntry.EntryId,
            token);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(token);
        viewModel.UpdateLibrarySelection(null, [current, first, second]);
        AudioSessionState before = session.GetState();

        AudioLibraryBatchPlayNextResult? result = await PlaceAsync(
            viewModel,
            [Selection(first, 1), Selection(second, 2)],
            token);

        AudioLibraryBatchPlayNextResult placed =
            Assert.IsType<AudioLibraryBatchPlayNextResult>(result);
        Assert.Equal(AudioLibraryBatchPlayNextKind.Placed, placed.Kind);
        Assert.Equal(1, placed.AddedCount);
        Assert.Equal(1, placed.MovedCount);
        Assert.Equal(before.QueueRevision + 1, placed.QueueRevision);
        AudioSessionState after = session.GetState();
        Assert.Equal(
            [
                currentEntry.EntryId,
                firstEntry.EntryId,
                second.Id
            ],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(firstEntry, after.Queue.Entries.Single(entry => entry.EntryId == firstEntry.EntryId));
        Assert.Single(after.Queue.Entries, entry => entry.EntryId == second.Id);
        Assert.DoesNotContain(after.Queue.Entries, entry => entry.EntryId == first.Id);
    }
    private static Task<AudioLibraryBatchPlayNextResult?> PlaceAsync(
        AudioPlayerViewModel viewModel,
        IReadOnlyList<LibrarySelectionEntry> selection,
        CancellationToken cancellationToken) =>
        viewModel.PlaceLibrarySelectionAfterCurrentAsync(
                selection,
                () => true,
                cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

    private static LibrarySelectionEntry Selection(
        LibraryAssetDto card,
        int ordinal) =>
        new(card.Id, card.MetadataVersion, ordinal);

    private static AudioQueueEntry QueueEntry(
        LibraryAssetDto card,
        Guid entryId) =>
        new(
            entryId,
            new AudioAssetReference(card.Id, card.MetadataVersion));

    private static AudioQueueEntry Entry() => new(
        Guid.NewGuid(),
        new AudioAssetReference(Guid.NewGuid(), 3));

    private static LibraryAssetDto Card(
        string name,
        int seed,
        LibraryLifecycleState? lifecycle = null,
        LibraryAssetAvailability? availability = null) => new(
            Guid.Parse($"00000000-0000-0000-0000-{seed:000000000000}"),
            name + ".wav",
            name,
            MediaKind.Audio,
            new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero)
                .AddSeconds(seed),
            MetadataVersion: seed,
            Availability: availability,
            LifecycleState: lifecycle);

    private static AudioSpaceBinding Binding(string name) => new(
        WriterSessionReference.ForLegacy(
            new LegacyOwnerInstanceId(Guid.NewGuid()),
            Guid.NewGuid(),
            Guid.NewGuid()),
        new RootIdentity(1, "00000000000000000000000000000001"),
        Path.Combine(AppContext.BaseDirectory, name + ".db"),
        Path.Combine(AppContext.BaseDirectory, name + "-library"));

    private sealed class Provider(AudioPlaybackSession session)
        : IAudioLibrarySessionProvider
    {
        public Task<AudioPlaybackSession> GetOrCreateAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(session);
        }
    }

    private sealed class BlockingProvider(AudioPlaybackSession session)
        : IAudioLibrarySessionProvider
    {
        private readonly TaskCompletionSource _release = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<AudioPlaybackSession> GetOrCreateAsync(
            CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            return session;
        }

        public void Release() => _release.TrySetResult();
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Enqueue(Action callback)
        {
            ArgumentNullException.ThrowIfNull(callback);
            callback();
        }
    }

    private sealed class MemoryStore(AudioSpaceBinding binding)
        : IAudioQueueProgressStore
    {
        public AudioSpaceBinding Binding => binding;
        public AudioStoredSession? Stored { get; set; }
        public int LoadCalls { get; private set; }
        public int SaveCalls { get; private set; }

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
    private sealed class Access(AudioSpaceBinding binding) : IAudioSourceAccess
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

        public async ValueTask DisposeAsync()
        {
            await Content.DisposeAsync();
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
        public TimeSpan Duration { get; } = TimeSpan.FromMinutes(1);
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
            return Task.FromResult(Publish(new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Paused,
                _position,
                Duration,
                PlaybackRate: PlaybackRate)));
        }

        public Task<AudioPlaybackObservation> SeekAsync(
            Guid playbackId,
            TimeSpan position,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SeekCalls++;
            _position = position;
            return Task.FromResult(Publish(new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Paused,
                position,
                Duration,
                PlaybackRate: PlaybackRate)));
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

        private AudioPlaybackObservation Publish(
            AudioPlaybackObservation observation)
        {
            PlaybackChanged?.Invoke(observation);
            return observation;
        }
    }
}