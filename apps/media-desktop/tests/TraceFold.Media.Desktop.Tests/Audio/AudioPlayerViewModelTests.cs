using System.Reflection;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Controls;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.UI.Xaml;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Audio;

/// <summary>
/// Pure UI/session seam definitions. The supplied player and source are fakes;
/// no MediaPlayer, file access, codec or audio output is exercised.
/// </summary>
public sealed class AudioPlayerViewModelTests
{
    [Fact]
    public void User_volume_returning_to_the_published_value_is_still_queued()
    {
        Assert.True(MiniPlayerControl.ShouldQueueVolumeSliderChange(
            programmaticSynchronization: false,
            oldValue: 25,
            newValue: 100,
            publishedVolumePercent: 100));
        Assert.False(MiniPlayerControl.ShouldQueueVolumeSliderChange(
            programmaticSynchronization: true,
            oldValue: 25,
            newValue: 100,
            publishedVolumePercent: 100));
        Assert.False(MiniPlayerControl.ShouldApplyPublishedVolumeToSlider(
            userChangePumpRunning: true,
            publishedVolumePercent: 25,
            pendingVolumePercent: 100));
        Assert.True(MiniPlayerControl.ShouldApplyPublishedVolumeToSlider(
            userChangePumpRunning: true,
            publishedVolumePercent: 100,
            pendingVolumePercent: 100));
    }

    [Fact]
    public void Append_labels_use_the_bilingual_resource_route()
    {
        var chinese = UiStringTestData.FromResources(
            "zh-Hans",
            UiTextKey.AudioAppendSelected,
            UiTextKey.AudioAppendAlbum);
        var english = UiStringTestData.FromResources(
            "en-US",
            UiTextKey.AudioAppendSelected,
            UiTextKey.AudioAppendAlbum);

        Assert.Equal(
            "追加到当前队列",
            chinese.Get(UiTextKey.AudioAppendSelected));
        Assert.Equal(
            "Add to current queue",
            english.Get(UiTextKey.AudioAppendSelected));
        Assert.Equal(
            "将专辑加入当前队列",
            chinese.Get(UiTextKey.AudioAppendAlbum));
        Assert.Equal(
            "Add album to current queue",
            english.Get(UiTextKey.AudioAppendAlbum));
    }

    [Fact]
    public void Batch_append_messages_are_bilingual_resources()
    {
        string[] keys =
        [
            UiTextKey.AudioBatchAppendAddedFormat,
            UiTextKey.AudioBatchAppendAddedToEmptyFormat,
            UiTextKey.AudioBatchAppendAlreadyQueuedFormat,
            UiTextKey.AudioBatchAppendQueueFull,
            UiTextKey.AudioBatchAppendUnavailable
        ];
        var chinese = UiStringTestData.FromResources("zh-Hans", keys);
        var english = UiStringTestData.FromResources("en-US", keys);

        Assert.Contains(
            "空队列",
            chinese.Get(UiTextKey.AudioBatchAppendAddedToEmptyFormat),
            StringComparison.Ordinal);
        Assert.Contains(
            "empty queue",
            english.Get(UiTextKey.AudioBatchAppendAddedToEmptyFormat),
            StringComparison.Ordinal);
        Assert.Contains(
            "512",
            chinese.Get(UiTextKey.AudioBatchAppendQueueFull),
            StringComparison.Ordinal);
        Assert.Contains(
            "512",
            english.Get(UiTextKey.AudioBatchAppendQueueFull),
            StringComparison.Ordinal);
        Assert.Contains(
            "Active",
            chinese.Get(UiTextKey.AudioBatchAppendUnavailable),
            StringComparison.Ordinal);
        Assert.Contains(
            "Active",
            english.Get(UiTextKey.AudioBatchAppendUnavailable),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Album_identity_uses_the_same_ascii_case_rule_as_sqlite_nocase()
    {
        Assert.True(AudioAlbumIdentity.Equals("Album", "album"));
        Assert.True(AudioAlbumIdentity.Equals("Album A", "ALBUM a"));
        Assert.False(AudioAlbumIdentity.Equals("Été", "ÉTÉ"));
        Assert.False(AudioAlbumIdentity.Equals("été", "ÉTÉ"));
    }

    [Fact]
    public void Queue_locate_resources_are_bilingual()
    {
        var chinese = UiStringTestData.FromResources(
            "zh-Hans",
            UiTextKey.AudioQueueLocateAction,
            UiTextKey.AudioQueueLocateMetadataPending,
            UiTextKey.AudioQueueLocateMetadataUnavailable,
            UiTextKey.AudioQueueLocatePartialLoadingFormat,
            UiTextKey.AudioQueueLocatePartialUnavailableFormat,
            UiTextKey.AudioQueueLocateEmpty,
            UiTextKey.AudioQueueLocateShowMore,
            UiTextKey.AudioQueueLocateFocusingFormat,
            UiTextKey.AudioQueueLocateFocusFailed,
            UiTextKey.AudioQueueSongTitleFormat,
            UiTextKey.AudioQueueLocateDescriptionFormat,
            UiTextKey.AudioQueueLocateResultWithSongTitleAccessibleFormat);
        var english = UiStringTestData.FromResources(
            "en-US",
            UiTextKey.AudioQueueLocateAction,
            UiTextKey.AudioQueueLocateMetadataPending,
            UiTextKey.AudioQueueLocateMetadataUnavailable,
            UiTextKey.AudioQueueLocatePartialLoadingFormat,
            UiTextKey.AudioQueueLocatePartialUnavailableFormat,
            UiTextKey.AudioQueueLocateEmpty,
            UiTextKey.AudioQueueLocateShowMore,
            UiTextKey.AudioQueueLocateFocusingFormat,
            UiTextKey.AudioQueueLocateFocusFailed,
            UiTextKey.AudioQueueSongTitleFormat,
            UiTextKey.AudioQueueLocateDescriptionFormat,
            UiTextKey.AudioQueueLocateResultWithSongTitleAccessibleFormat);

        Assert.Equal(
            "在队列中查找",
            chinese.Get(UiTextKey.AudioQueueLocateAction));
        Assert.Equal(
            "Find in queue",
            english.Get(UiTextKey.AudioQueueLocateAction));
        Assert.Contains(
            "正在载入",
            chinese.Get(UiTextKey.AudioQueueLocateMetadataPending),
            StringComparison.Ordinal);
        Assert.Contains(
            "Loading",
            english.Get(UiTextKey.AudioQueueLocateMetadataPending),
            StringComparison.Ordinal);
        Assert.Contains(
            "无法可靠确认",
            chinese.Get(UiTextKey.AudioQueueLocateMetadataUnavailable),
            StringComparison.Ordinal);
        Assert.Contains(
            "cannot be confirmed",
            english.Get(UiTextKey.AudioQueueLocateMetadataUnavailable),
            StringComparison.Ordinal);
        Assert.Contains(
            "正在载入",
            chinese.Get(UiTextKey.AudioQueueLocatePartialLoadingFormat),
            StringComparison.Ordinal);
        Assert.Contains(
            "will update automatically",
            english.Get(
                UiTextKey.AudioQueueLocatePartialLoadingFormat),
            StringComparison.Ordinal);
        Assert.Contains(
            "结果可能不完整",
            chinese.Get(
                UiTextKey.AudioQueueLocatePartialUnavailableFormat),
            StringComparison.Ordinal);
        Assert.Contains(
            "may be incomplete",
            english.Get(
                UiTextKey.AudioQueueLocatePartialUnavailableFormat),
            StringComparison.Ordinal);
        Assert.Contains(
            "没有符合",
            chinese.Get(UiTextKey.AudioQueueLocateEmpty),
            StringComparison.Ordinal);
        Assert.Contains(
            "No entries",
            english.Get(UiTextKey.AudioQueueLocateEmpty),
            StringComparison.Ordinal);
        Assert.Equal(
            "显示更多匹配",
            chinese.Get(UiTextKey.AudioQueueLocateShowMore));
        Assert.Equal(
            "Show more matches",
            english.Get(UiTextKey.AudioQueueLocateShowMore));
        Assert.Contains(
            "无法聚焦",
            chinese.Get(UiTextKey.AudioQueueLocateFocusFailed),
            StringComparison.Ordinal);
        Assert.Contains(
            "could not be focused",
            english.Get(UiTextKey.AudioQueueLocateFocusFailed),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Queue_heading_handles_empty_missing_and_visible_order_states()
    {
        IUiStringProvider strings = UiStringTestData.Library();
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        Guid third = Guid.NewGuid();
        AudioQueueEntry[] entries =
        [
            Entry(first),
            Entry(second),
            Entry(third),
        ];
        AudioSpaceBinding binding = Binding();

        AudioQueueSnapshot empty = new(
            binding,
            [],
            null,
            new Dictionary<Guid, AudioSavedProgress>());
        AudioQueueSnapshot missingCurrent = new(
            binding,
            entries,
            Guid.NewGuid(),
            new Dictionary<Guid, AudioSavedProgress>());
        AudioQueueSnapshot currentSecond = new(
            binding,
            entries,
            second,
            new Dictionary<Guid, AudioSavedProgress>(),
            PlaybackOrder: [third, first, second]);

        Assert.Equal(
            "播放队列 · 0 首",
            AudioPlayerViewModel.FormatQueueHeading(strings, empty));
        Assert.Equal(
            "播放队列 · 3 首",
            AudioPlayerViewModel.FormatQueueHeading(strings, missingCurrent));
        Assert.Equal(
            "播放队列 · 第 2/3 首",
            AudioPlayerViewModel.FormatQueueHeading(strings, currentSecond));
    }

    [Fact]
    public void Queue_heading_english_count_format_handles_zero_one_and_many()
    {
        IUiStringProvider strings = UiStringTestData.FromResources(
            "en-US",
            UiTextKey.AudioQueueHeadingCountFormat,
            UiTextKey.AudioQueueHeadingPositionFormat);
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry[] one = [Entry(Guid.NewGuid())];
        AudioQueueEntry[] many =
        [
            Entry(Guid.NewGuid()),
            Entry(Guid.NewGuid()),
            Entry(Guid.NewGuid()),
        ];

        Assert.Equal(
            "Playback queue · Total tracks: 0",
            AudioPlayerViewModel.FormatQueueHeading(
                strings,
                new(
                    binding,
                    [],
                    null,
                    new Dictionary<Guid, AudioSavedProgress>())));
        Assert.Equal(
            "Playback queue · Total tracks: 1",
            AudioPlayerViewModel.FormatQueueHeading(
                strings,
                new(
                    binding,
                    one,
                    Guid.NewGuid(),
                    new Dictionary<Guid, AudioSavedProgress>())));
        Assert.Equal(
            "Playback queue · Total tracks: 3",
            AudioPlayerViewModel.FormatQueueHeading(
                strings,
                new(
                    binding,
                    many,
                    Guid.NewGuid(),
                    new Dictionary<Guid, AudioSavedProgress>())));
    }

    [Fact]
    public async Task Selected_audio_builds_the_application_queue_without_a_second_store()
    {
        AudioAsset cardA = Asset("First track", 1);
        AudioAsset cardB = Asset("Second track", 2);
        var cards = new[] { cardA.Card, cardB.Card };
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(
            access, player, store: null, shuffleRandom: new Random(1));
        var provider = new Provider(session);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            provider);

        viewModel.UpdateLibrarySelection(
            Details(cardA.Card, "Artist A", "Album A"),
            cards);

        Assert.True(viewModel.HasSelectedTrack);
        Assert.True(viewModel.CanPlaySelected);
        Assert.Equal("First track", viewModel.SelectedTitle);
        Assert.Equal("Artist A", viewModel.SelectedArtist);

        await viewModel.PlaySelectedCommand.ExecuteAsync(null);

        AudioSessionState state = session.GetState();
        Assert.Equal(2, state.Queue.Entries.Count);
        Assert.Equal(cardA.Card.Id, state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, state.State);
        Assert.Equal(2, viewModel.QueueRows.Count);
        Assert.Equal("First track", viewModel.CurrentTitle);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(1, player.PrepareCalls);
        Assert.Equal(1, player.PlayCalls);
    }

    [Fact]
    public async Task Append_selected_track_keeps_a_playing_queue_and_does_not_duplicate()
    {
        AudioAsset cardA = Asset("Track A", 1);
        AudioAsset cardB = Asset("Track B", 2);
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));

        viewModel.UpdateLibrarySelection(
            Details(cardA.Card),
            [cardA.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        player.PublishTick(TimeSpan.FromSeconds(17));
        viewModel.UpdateLibrarySelection(
            Details(cardB.Card),
            [cardB.Card]);

        Assert.True(viewModel.CanAppendSelected);
        await viewModel.AppendSelectedCommand.ExecuteAsync(null);

        AudioSessionState appended = session.GetState();
        Assert.Equal(
            [cardA.Card.Id, cardB.Card.Id],
            appended.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(cardA.Card.Id, appended.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, appended.State);
        Assert.Equal(TimeSpan.FromSeconds(17), appended.Position);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(2, viewModel.QueueRows.Count);

        await viewModel.AppendSelectedCommand.ExecuteAsync(null);

        Assert.Equal(2, session.GetState().Queue.Entries.Count);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioAppendAlreadyQueued),
            viewModel.StatusMessage);
        Assert.Equal(cardA.Card.Id, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        Assert.Equal(TimeSpan.FromSeconds(17), session.GetState().Position);
    }

    [Fact]
    public async Task Play_next_moves_the_exact_selected_track_after_current_without_interrupting_it()
    {
        AudioAsset cardA = Asset("Current track", 1);
        AudioAsset cardB = Asset("Same title", 2);
        AudioAsset cardC = Asset("Same title", 3);
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(cardA.Card),
            [cardA.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        player.PublishTick(TimeSpan.FromSeconds(17));
        AudioQueueEntry current = new(
            cardA.Card.Id,
            new AudioAssetReference(
                cardA.Card.Id,
                cardA.Card.MetadataVersion));
        AudioQueueEntry later = new(
            cardC.Card.Id,
            new AudioAssetReference(
                cardC.Card.Id,
                cardC.Card.MetadataVersion));
        await session.SetQueueAsync(
            [current, later],
            current.EntryId,
            TestContext.Current.CancellationToken);
        viewModel.UpdateLibrarySelection(
            Details(cardB.Card),
            [cardB.Card]);

        Assert.True(viewModel.CanPlayNextSelected);
        await viewModel.PlayNextSelectedCommand.ExecuteAsync(null);

        AudioSessionState inserted = session.GetState();
        Assert.Equal(
            [cardA.Card.Id, cardB.Card.Id, cardC.Card.Id],
            inserted.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(cardA.Card.Id, inserted.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, inserted.State);
        Assert.Equal(TimeSpan.FromSeconds(17), inserted.Position);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(1, player.PrepareCalls);
        Assert.Equal(1, player.PlayCalls);
        long revision = inserted.QueueRevision;

        await viewModel.PlayNextSelectedCommand.ExecuteAsync(null);

        Assert.Equal(revision, session.GetState().QueueRevision);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioInsertNextNoChange),
            viewModel.StatusMessage);
        Assert.Equal(cardA.Card.Id, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        Assert.Equal(TimeSpan.FromSeconds(17), session.GetState().Position);

        await session.SetPlaybackOptionsAsync(
            AudioRepeatMode.Off,
            shuffle: true,
            TestContext.Current.CancellationToken);
        Assert.False(viewModel.CanPlayNextSelected);
        Assert.False(viewModel.PlayNextSelectedCommand.CanExecute(null));

        await session.SetPlaybackOptionsAsync(
            AudioRepeatMode.One,
            shuffle: false,
            TestContext.Current.CancellationToken);
        Assert.False(viewModel.CanPlayNextSelected);
        Assert.False(viewModel.PlayNextSelectedCommand.CanExecute(null));
    }

    [Fact]
    public async Task Play_next_reports_ambiguous_duplicate_entries_without_changing_playback()
    {
        AudioAsset cardA = Asset("Current track", 1);
        AudioAsset cardB = Asset("Selected track", 2);
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        AudioQueueEntry current = new(
            cardA.Card.Id,
            new AudioAssetReference(
                cardA.Card.Id,
                cardA.Card.MetadataVersion));
        AudioQueueEntry firstB = new(
            Guid.NewGuid(),
            new AudioAssetReference(
                cardB.Card.Id,
                cardB.Card.MetadataVersion));
        AudioQueueEntry secondB = new(
            Guid.NewGuid(),
            new AudioAssetReference(
                cardB.Card.Id,
                cardB.Card.MetadataVersion));
        await session.SetQueueAsync(
            [current, firstB, secondB],
            current.EntryId,
            TestContext.Current.CancellationToken);
        await session.PlayAsync(TestContext.Current.CancellationToken);
        player.PublishTick(TimeSpan.FromSeconds(17));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(
            TestContext.Current.CancellationToken);
        viewModel.UpdateLibrarySelection(
            Details(cardB.Card),
            [cardB.Card]);
        long revision = session.GetState().QueueRevision;

        Assert.True(viewModel.CanPlayNextSelected);
        await viewModel.PlayNextSelectedCommand.ExecuteAsync(null);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioInsertNextAmbiguous),
            viewModel.StatusMessage);
        Assert.Equal(revision, state.QueueRevision);
        Assert.Equal(
            [current.EntryId, firstB.EntryId, secondB.EntryId],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(current.EntryId, state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, state.State);
        Assert.Equal(TimeSpan.FromSeconds(17), state.Position);
        Assert.Equal(1, access.OpenCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Single_track_queue_edit_rechecks_library_selection_after_session_wait(bool playNext)
    {
        var token = TestContext.Current.CancellationToken;
        var current = Asset("Current", 1104);
        var selected = Asset("Same title", 1105);
        var replacement = Asset("Same title", 1106);
        var binding = Binding();
        var store = new BlockingSaveStoredSession(binding);
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(access, player, store, shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(), UiStringTestData.Library(), new Provider(session));
        viewModel.UpdateLibrarySelection(Details(current.Card), [current.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        player.PublishTick(TimeSpan.FromSeconds(12));
        viewModel.UpdateLibrarySelection(Details(selected.Card), [selected.Card, replacement.Card]);
        var command = playNext ? viewModel.PlayNextSelectedCommand : viewModel.AppendSelectedCommand;
        Assert.True(command.CanExecute(null));
        AudioSessionState before = session.GetState();

        store.BlockSaves = true;
        Task flush = session.FlushAsync(token);
        await store.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Task pending;
        try
        {
            pending = command.ExecuteAsync(null);
            Assert.False(pending.IsCompleted);
            Assert.False(viewModel.CanAppendSelected);
            Assert.False(viewModel.CanPlayNextSelected);
            viewModel.UpdateLibrarySelection(Details(replacement.Card), [selected.Card, replacement.Card]);
        }
        finally
        {
            store.ReleaseSave.TrySetResult();
        }
        await Task.WhenAll(flush, pending).WaitAsync(TimeSpan.FromSeconds(5), token);

        AudioSessionState after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(current.Card.Id, Assert.Single(after.Queue.Entries).EntryId);
        Assert.Equal(before.Queue.CurrentEntryId, after.Queue.CurrentEntryId);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.DoesNotContain("Same title", viewModel.StatusMessage, StringComparison.Ordinal);
        viewModel.SetTransportStatus("Screen refreshed");
        Assert.Contains(UiStringTestData.Library().Get(UiTextKey.AudioQueueEditSuperseded),
            viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.True(command.CanExecute(null));

        await command.ExecuteAsync(null);
        AudioSessionState retry = session.GetState();
        Assert.Equal([current.Card.Id, replacement.Card.Id],
            retry.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(before.Position, retry.Position);
        Assert.Equal(before.Queue.CurrentEntryId, retry.Queue.CurrentEntryId);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(1, player.PlayCalls);
        Assert.Equal(0, player.StopCalls);
        viewModel.SetTransportStatus(null);
        Assert.Contains("Same title", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(UiStringTestData.Library().Get(UiTextKey.AudioQueueEditSuperseded),
            viewModel.StatusMessage, StringComparison.Ordinal);
        viewModel.UpdateLibrarySelection(Details(current.Card), [current.Card]);
        viewModel.SetTransportStatus("Changed");
        Assert.DoesNotContain("Same title", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Single_track_queue_edit_waiting_on_store_honors_seal_or_cancel(
        bool playNext, bool seal)
    {
        var token = TestContext.Current.CancellationToken;
        var current = Asset("Current", 1201);
        var selected = Asset("Later", 1202);
        var binding = Binding();
        var store = new BlockingSaveStoredSession(binding);
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(access, player, store, shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(), UiStringTestData.Library(), new Provider(session));
        viewModel.UpdateLibrarySelection(Details(current.Card), [current.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        viewModel.UpdateLibrarySelection(Details(selected.Card), [selected.Card]);
        var command = playNext ? viewModel.PlayNextSelectedCommand : viewModel.AppendSelectedCommand;
        var before = session.GetState();

        store.BlockSaves = true;
        Task flush = session.FlushAsync(token);
        await store.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Task pending;
        try
        {
            pending = command.ExecuteAsync(null);
            Assert.False(pending.IsCompleted);
            if (seal)
                viewModel.SealTransportPresentation();
            else
                command.Cancel();
        }
        finally
        {
            store.ReleaseSave.TrySetResult();
        }
        await Task.WhenAll(flush, pending).WaitAsync(TimeSpan.FromSeconds(5), token);

        var after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(current.Card.Id, Assert.Single(after.Queue.Entries).EntryId);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
        Assert.Equal(!seal, command.CanExecute(null));
        Assert.DoesNotContain("Later", viewModel.StatusMessage, StringComparison.Ordinal);
        if (seal)
        {
            await command.ExecuteAsync(null);
            Assert.Equal(before.QueueRevision, session.GetState().QueueRevision);
        }
    }

    [Fact]
    public async Task Single_track_queue_edit_rejects_missing_changed_or_archived_selections()
    {
        var card = Asset("Same title", 1210).Card;
        var access = new Access(Binding());
        var session = new AudioPlaybackSession(access, new Player());
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(), UiStringTestData.Library(), new Provider(session));

        foreach (var changed in new[]
        {
            card with { Availability = LibraryAssetAvailability.ConfirmedMissing },
            card with { MetadataVersion = card.MetadataVersion + 1 },
            card with { LifecycleState = LibraryLifecycleState.Archived }
        })
        {
            viewModel.UpdateLibrarySelection(Details(card), [card]);
            Assert.True(viewModel.CanAppendSelected);
            viewModel.UpdateLibraryBrowseWindow([changed], null);
            Assert.False(viewModel.CanAppendSelected);
            await viewModel.AppendSelectedCommand.ExecuteAsync(null);
            viewModel.UpdateLibrarySelection(Details(card), [changed]);
            Assert.False(viewModel.CanAppendSelected);
            await viewModel.PlayNextSelectedCommand.ExecuteAsync(null);
        }

        Assert.Empty(session.GetState().Queue.Entries);
        viewModel.UpdateLibrarySelection(Details(card), [card]);
        await viewModel.AppendSelectedCommand.ExecuteAsync(null);
        Assert.Equal(card.Id, Assert.Single(session.GetState().Queue.Entries).EntryId);
        Assert.Equal(AudioPlaybackState.Paused, session.GetState().State);
        Assert.Equal(0, access.OpenCalls);
    }

    [Theory]
    [InlineData(true, "zh-Hans")]
    [InlineData(false, "en-US")]
    public async Task Single_track_queue_edit_reports_both_in_memory_result_and_persistence_conflict(
        bool playNext, string language)
    {
        var current = Asset("Current", 1220);
        var selected = Asset("Target", 1221);
        var binding = Binding();
        var store = new BlockingSaveStoredSession(binding);
        var session = new AudioPlaybackSession(new Access(binding), new Player(), store);
        var strings = UiStringTestData.FromResources(language);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(), strings, new Provider(session));
        viewModel.UpdateLibrarySelection(Details(current.Card), [current.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        viewModel.UpdateLibrarySelection(Details(selected.Card), [selected.Card]);
        store.ConflictNextSave = true;

        var command = playNext ? viewModel.PlayNextSelectedCommand : viewModel.AppendSelectedCommand;
        await command.ExecuteAsync(null);

        Assert.Equal(AudioPersistenceStatus.Conflict, session.GetState().Persistence);
        Assert.Equal([current.Card.Id, selected.Card.Id],
            session.GetState().Queue.Entries.Select(entry => entry.EntryId));
        viewModel.SetTransportStatus("Refresh after conflict");
        Assert.Contains("Target", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains(strings.Get(UiTextKey.AudioPersistenceConflict),
            viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stale_selected_audio_is_not_appended_after_the_selection_changes()
    {
        AudioAsset cardA = Asset("Track A", 1);
        AudioAsset cardB = Asset("Track B", 2);
        var playGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var access = new Access(Binding());
        var player = new Player { PlayGate = playGate };
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(cardA.Card),
            [cardA.Card]);

        Task playing =
            viewModel.PlaySelectedCommand.ExecuteAsync(null);
        await player.PlayStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        Task appending =
            viewModel.AppendSelectedCommand.ExecuteAsync(null);
        viewModel.UpdateLibrarySelection(
            Details(cardB.Card),
            [cardB.Card]);
        playGate.TrySetResult();
        await Task.WhenAll(playing, appending).WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(
            [cardA.Card.Id],
            session.GetState().Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(cardA.Card.Id, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        Assert.Equal(1, access.OpenCalls);
        Assert.DoesNotContain(
            "Track B",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Selected_audio_exposes_tags_only_for_the_current_active_track()
    {
        AudioAsset first = Asset("First track", 11);
        AudioAsset second = Asset("Second track", 12);
        var image = new LibraryAssetDto(
            Guid.Parse("00000000-0000-0000-0000-000000000099"),
            "cover.jpg",
            "Cover",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-10-28T00:00:00Z"));
        var cards = new[] { first.Card, second.Card, image };
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library());

        viewModel.UpdateLibrarySelection(
            Details(
                first.Card,
                artist: "Artist A",
                album: "Album A",
                albumArtist: "Album Artist A",
                track: "02/12",
                disc: "1/2",
                year: "2024",
                songTitle: "Lantern Song"),
            cards);

        Assert.True(viewModel.HasSelectedTrack);
        Assert.Equal("First track", viewModel.SelectedTitle);
        Assert.Equal("Lantern Song", viewModel.SelectedSongTitle);
        Assert.Equal("Artist A", viewModel.SelectedArtist);
        Assert.Equal("Album A", viewModel.SelectedAlbum);
        Assert.Equal("Album Artist A", viewModel.SelectedAlbumArtist);
        Assert.Equal("02/12", viewModel.SelectedTrackNumber);
        Assert.Equal("1/2", viewModel.SelectedDiscNumber);
        Assert.Equal("2024", viewModel.SelectedYear);

        viewModel.UpdateLibrarySelection(
            Details(
                second.Card,
                artist: "Artist B",
                track: "03/12"),
            cards);

        Assert.Equal("Artist B", viewModel.SelectedArtist);
        Assert.Equal("未知", viewModel.SelectedSongTitle);
        Assert.Equal(string.Empty, viewModel.SelectedAlbum);
        Assert.Equal("未知", viewModel.SelectedAlbumArtist);
        Assert.Equal("03/12", viewModel.SelectedTrackNumber);
        Assert.Equal("未知", viewModel.SelectedDiscNumber);
        Assert.Equal("未知", viewModel.SelectedYear);

        viewModel.UpdateLibrarySelection(Details(image), cards);
        Assert.False(viewModel.HasSelectedTrack);
        Assert.Equal(string.Empty, viewModel.SelectedSongTitle);
        Assert.Equal(string.Empty, viewModel.SelectedAlbumArtist);
        Assert.Equal(string.Empty, viewModel.SelectedTrackNumber);
        Assert.Equal(string.Empty, viewModel.SelectedDiscNumber);
        Assert.Equal(string.Empty, viewModel.SelectedYear);

        viewModel.UpdateLibrarySelection(null, cards);
        Assert.False(viewModel.HasSelectedTrack);
        Assert.Equal(string.Empty, viewModel.SelectedAlbumArtist);
    }

    [Fact]
    public async Task Deferred_library_queue_loader_waits_for_play_and_includes_later_page_audio()
    {
        AudioAsset firstPageAudio = Asset("First-page track", 1);
        AudioAsset secondPageAudio = Asset("Second-page track", 2);
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player(),
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        int loaderCalls = 0;

        viewModel.UpdateLibrarySelection(
            Details(firstPageAudio.Card),
            [firstPageAudio.Card],
            cancellationToken =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                loaderCalls++;
                return Task.FromResult<IReadOnlyList<LibraryAssetDto>>(
                    [firstPageAudio.Card, secondPageAudio.Card]);
            });

        Assert.True(viewModel.CanPlaySelected);
        Assert.Equal(0, loaderCalls);
        Assert.Empty(session.GetState().Queue.Entries);

        await viewModel.PlaySelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, loaderCalls);
        Assert.Equal(
            [firstPageAudio.Card.Id, secondPageAudio.Card.Id],
            session.GetState().Queue.Entries
                .Select(entry => entry.EntryId));
        Assert.Equal(
            firstPageAudio.Card.Id,
            session.GetState().Queue.CurrentEntryId);
    }

    [Fact]
    public async Task Complete_album_track_loader_order_drives_the_queue()
    {
        AudioAsset tenth = Asset("Track 10", 10);
        AudioAsset second = Asset("Track 2", 2);
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player(),
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(tenth.Card),
            [tenth.Card],
            _ => Task.FromResult<IReadOnlyList<LibraryAssetDto>>(
                [second.Card, tenth.Card]));

        await viewModel.PlaySelectedCommand.ExecuteAsync(null);

        Assert.Equal(
            [second.Card.Id, tenth.Card.Id],
            session.GetState().Queue.Entries
                .Select(entry => entry.EntryId));
        Assert.Equal(
            tenth.Card.Id,
            session.GetState().Queue.CurrentEntryId);
    }

    [Fact]
    public async Task Album_playback_filters_exact_album_artist_and_orders_disc_track()
    {
        AudioAsset track2 = Asset("Track 2", 102);
        AudioAsset track10 = Asset("Track 10", 110);
        AudioAsset disc2Track1 = Asset("Disc 2 Track 1", 201);
        AudioAsset otherArtist = Asset("Other artist", 301);
        AudioAsset otherAlbum = Asset("Other album", 401);
        LibraryAssetDto TrackCard(
            AudioAsset asset,
            string album,
            string albumArtist,
            string track,
            string disc) =>
            asset.Card with
            {
                AudioMetadata = Details(
                    asset.Card,
                    artist: albumArtist,
                    album: album,
                    albumArtist: albumArtist,
                    track: track,
                    disc: disc).AudioMetadata
            };
        LibraryAssetDto track2Card = TrackCard(
            track2,
            "Album A",
            "Album Artist A",
            "2",
            "1/2");
        LibraryAssetDto track10Card = TrackCard(
            track10,
            "Album A",
            "Album Artist A",
            "10",
            "1/2");
        LibraryAssetDto disc2Card = TrackCard(
            disc2Track1,
            "Album A",
            "Album Artist A",
            "1",
            "2/2");
        LibraryAssetDto otherArtistCard = TrackCard(
            otherArtist,
            "Album A",
            "Album Artist B",
            "1",
            "1/2");
        LibraryAssetDto otherAlbumCard = TrackCard(
            otherAlbum,
            "Album B",
            "Album Artist A",
            "1",
            "1/2");
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player(),
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        int albumLoadCalls = 0;
        bool includeTrack10 = true;

        viewModel.UpdateLibrarySelection(
            Details(
                track2.Card,
                artist: "Album Artist A",
                album: "Album A",
                albumArtist: "Album Artist A",
                track: "2",
                disc: "1/2"),
            [track2.Card],
            completeAlbumItemsLoader: _ =>
            {
                albumLoadCalls += 1;
                var items = new List<LibraryAssetDto>();
                if (includeTrack10)
                    items.Add(track10Card);
                items.Add(otherAlbumCard);
                items.Add(track2Card);
                items.Add(otherArtistCard);
                items.Add(disc2Card);
                return Task.FromResult<
                    IReadOnlyList<LibraryAssetDto>>(items);
            });

        Assert.True(viewModel.CanPlayAlbum);
        await viewModel.PlayAlbumCommand.ExecuteAsync(null);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            [track2.Card.Id, track10.Card.Id, disc2Track1.Card.Id],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(track2.Card.Id, state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, state.State);
        Assert.Equal(1, albumLoadCalls);

        await viewModel.PlayAlbumCommand.ExecuteAsync(null);
        Assert.Equal(
            [track2.Card.Id, track10.Card.Id, disc2Track1.Card.Id],
            session.GetState().Queue.Entries
                .Select(entry => entry.EntryId));
        Assert.Equal(2, albumLoadCalls);

        includeTrack10 = false;
        await viewModel.PlayAlbumCommand.ExecuteAsync(null);
        Assert.Equal(
            [track2.Card.Id, disc2Track1.Card.Id],
            session.GetState().Queue.Entries
                .Select(entry => entry.EntryId));
        Assert.Equal(3, albumLoadCalls);

        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        Assert.Equal(
            [track2.Card.Id],
            session.GetState().Queue.Entries
                .Select(entry => entry.EntryId));
    }

    [Fact]
    public async Task Append_album_adds_available_tracks_without_interrupting_current_playback()
    {
        AudioAsset current = Asset("Current", 501);
        AudioAsset track2 = Asset("Track 2", 502);
        AudioAsset track10 = Asset("Track 10", 503);
        AudioAsset disc2Track1 = Asset("Disc 2 Track 1", 504);
        AudioAsset otherArtist = Asset("Other artist", 505);
        AudioAsset otherAlbum = Asset("Other album", 506);
        AudioAsset missing = Asset("Missing", 507);
        LibraryAssetDto TrackCard(
            AudioAsset asset,
            string album,
            string albumArtist,
            string track,
            string disc,
            bool isAvailable = true) =>
            asset.Card with
            {
                Availability = isAvailable
                    ? null
                    : LibraryAssetAvailability.ConfirmedMissing,
                AudioMetadata = Details(
                    asset.Card,
                    artist: albumArtist,
                    album: album,
                    albumArtist: albumArtist,
                    track: track,
                    disc: disc).AudioMetadata
            };
        LibraryAssetDto track2Card = TrackCard(
            track2,
            "Album A",
            "Album Artist A",
            "2",
            "1/2");
        LibraryAssetDto track10Card = TrackCard(
            track10,
            "Album A",
            "Album Artist A",
            "10",
            "1/2");
        LibraryAssetDto disc2Card = TrackCard(
            disc2Track1,
            "Album A",
            "Album Artist A",
            "1",
            "2/2");
        LibraryAssetDto otherArtistCard = TrackCard(
            otherArtist,
            "Album A",
            "Album Artist B",
            "1",
            "1/2");
        LibraryAssetDto otherAlbumCard = TrackCard(
            otherAlbum,
            "Album B",
            "Album Artist A",
            "1",
            "1/2");
        LibraryAssetDto missingCard = TrackCard(
            missing,
            "Album A",
            "Album Artist A",
            "3",
            "1/2",
            isAvailable: false);
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(current.Card),
            [current.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        player.PublishTick(TimeSpan.FromSeconds(17));
        await session.AppendQueueEntriesAsync(
            [new(
                track2.Card.Id,
                new AudioAssetReference(
                    track2.Card.Id,
                    track2.Card.MetadataVersion))],
            TestContext.Current.CancellationToken);
        int openCalls = access.OpenCalls;
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        int libraryLoadCalls = 0;
        int albumLoadCalls = 0;

        viewModel.UpdateLibrarySelection(
            Details(
                track2.Card,
                artist: "Album Artist A",
                album: "Album A",
                albumArtist: "Album Artist A",
                track: "2",
                disc: "1/2"),
            [track2.Card],
            completeLibraryItemsLoader: _ =>
            {
                libraryLoadCalls += 1;
                return Task.FromResult<
                    IReadOnlyList<LibraryAssetDto>>(
                    [track2.Card]);
            },
            completeAlbumItemsLoader: _ =>
            {
                albumLoadCalls += 1;
                return Task.FromResult<
                    IReadOnlyList<LibraryAssetDto>>(
                    [
                        track10Card,
                        otherAlbumCard,
                        missingCard,
                        disc2Card,
                        otherArtistCard,
                        track2Card
                    ]);
            });

        Assert.True(viewModel.CanAppendAlbum);
        await viewModel.AppendAlbumCommand.ExecuteAsync(null);

        AudioSessionState appended = session.GetState();
        Assert.Equal(
            [
                current.Card.Id,
                track2.Card.Id,
                track10.Card.Id,
                disc2Track1.Card.Id
            ],
            appended.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(current.Card.Id, appended.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, appended.State);
        Assert.Equal(TimeSpan.FromSeconds(17), appended.Position);
        Assert.Equal(openCalls, access.OpenCalls);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(0, libraryLoadCalls);
        Assert.Equal(1, albumLoadCalls);
        Assert.Equal(
            string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiStringTestData.Library().Get(
                    UiTextKey.AudioAppendAlbumAddedFormat),
                2),
            viewModel.StatusMessage);
        Assert.Equal(
            [
                "Current",
                "Track 2",
                "Track 10",
                "Disc 2 Track 1"
            ],
            viewModel.QueueRows.Select(row => row.Title));

        await viewModel.AppendAlbumCommand.ExecuteAsync(null);

        Assert.Equal(2, albumLoadCalls);
        Assert.Equal(
            [
                current.Card.Id,
                track2.Card.Id,
                track10.Card.Id,
                disc2Track1.Card.Id
            ],
            session.GetState().Queue.Entries
                .Select(entry => entry.EntryId));
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioAppendAlbumAlreadyQueued),
            viewModel.StatusMessage);
        Assert.Equal(openCalls, access.OpenCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(
            AudioPlaybackState.Playing,
            session.GetState().State);
        Assert.Equal(
            TimeSpan.FromSeconds(17),
            session.GetState().Position);
    }

    [Fact]
    public async Task Append_album_from_an_empty_queue_stays_paused_and_does_not_open_a_source()
    {
        AudioAsset track2 = Asset("Track 2", 601);
        AudioAsset track10 = Asset("Track 10", 602);
        LibraryAssetDto TrackCard(
            AudioAsset asset,
            string track) =>
            asset.Card with
            {
                AudioMetadata = Details(
                    asset.Card,
                    album: "Album A",
                    albumArtist: "Album Artist A",
                    track: track,
                    disc: "1").AudioMetadata
            };
        LibraryAssetDto track2Card = TrackCard(track2, "2");
        LibraryAssetDto track10Card = TrackCard(track10, "10");
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(
                track10.Card,
                album: "Album A",
                albumArtist: "Album Artist A",
                track: "10",
                disc: "1"),
            [track10.Card],
            completeAlbumItemsLoader: _ =>
                Task.FromResult<IReadOnlyList<LibraryAssetDto>>(
                    [track10Card, track2Card]));

        await viewModel.AppendAlbumCommand.ExecuteAsync(null);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            [track2.Card.Id, track10.Card.Id],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(track2.Card.Id, state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, state.State);
        Assert.Null(state.Position);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public async Task Batch_append_uses_query_order_and_preserves_existing_playback()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioAsset first = Asset("Same Horizon", 811);
        AudioAsset middle = Asset("Middle Track", 812);
        AudioAsset third = Asset("Same Horizon", 813);
        var access = new Access(Binding());
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        AudioQueueEntry existing = new(
            middle.Card.Id,
            new AudioAssetReference(
                middle.Card.Id,
                middle.Card.MetadataVersion));
        await session.SetQueueAsync([existing], existing.EntryId, token);
        await session.PlayAsync(token);
        player.PublishTick(TimeSpan.FromSeconds(17));
        int openCalls = access.OpenCalls;
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        AudioSessionState before = session.GetState();
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            null,
            [middle.Card, third.Card, first.Card]);
        LibrarySelectionEntry[] clickedInReverse =
        [
            new(
                third.Card.Id,
                third.Card.MetadataVersion,
                Ordinal: 1),
            new(
                first.Card.Id,
                first.Card.MetadataVersion,
                Ordinal: 0)
        ];

        AudioLibraryBatchAppendResult? result =
            await AppendBatchAsync(
                viewModel,
                clickedInReverse,
                token);

        AudioLibraryBatchAppendResult batch =
            Assert.IsType<AudioLibraryBatchAppendResult>(result);
        AudioSessionState after = session.GetState();
        Assert.Equal(AudioLibraryBatchAppendKind.Added, batch.Kind);
        Assert.Equal(2, batch.AddedCount);
        Assert.Equal(0, batch.DuplicateCount);
        Assert.False(batch.QueueWasEmpty);
        Assert.Equal(
            string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiStringTestData.Library().Get(
                    UiTextKey.AudioBatchAppendAddedFormat),
                2,
                0),
            batch.Message);
        Assert.Equal(
            [middle.Card.Id, first.Card.Id, third.Card.Id],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(middle.Card.Id, after.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(TimeSpan.FromSeconds(17), after.Position);
        Assert.Equal(before.QueueRevision + 1, after.QueueRevision);
        Assert.Equal(openCalls, access.OpenCalls);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(
            [middle.Card.Id, first.Card.Id, third.Card.Id],
            viewModel.QueueRows.Select(row => row.EntryId));
    }

    [Fact]
    public async Task Batch_append_to_empty_queue_reports_counts_and_never_autoplays()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioAsset first = Asset("Same Horizon", 821);
        AudioAsset second = Asset("Same Horizon", 822);
        AudioAsset third = Asset("Third Track", 823);
        var access = new Access(Binding());
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            access,
            player,
            store: null);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            null,
            [first.Card, second.Card, third.Card]);
        LibrarySelectionEntry[] firstTwo =
        [
            new(first.Card.Id, first.Card.MetadataVersion, 0),
            new(second.Card.Id, second.Card.MetadataVersion, 1)
        ];

        AudioLibraryBatchAppendResult empty =
            Assert.IsType<AudioLibraryBatchAppendResult>(
                await AppendBatchAsync(
                    viewModel,
                    firstTwo,
                    token));

        AudioSessionState afterEmpty = session.GetState();
        Assert.Equal(
            AudioLibraryBatchAppendKind.AddedToEmptyQueue,
            empty.Kind);
        Assert.Equal(2, empty.AddedCount);
        Assert.Equal(0, empty.DuplicateCount);
        Assert.True(empty.QueueWasEmpty);
        Assert.Equal(
            string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiStringTestData.Library().Get(
                    UiTextKey.AudioBatchAppendAddedToEmptyFormat),
                2),
            empty.Message);
        Assert.Equal(
            [first.Card.Id, second.Card.Id],
            afterEmpty.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(first.Card.Id, afterEmpty.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, afterEmpty.State);
        Assert.Null(afterEmpty.Position);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
        long fullRevision = afterEmpty.QueueRevision;

        AudioLibraryBatchAppendResult duplicate =
            Assert.IsType<AudioLibraryBatchAppendResult>(
                await AppendBatchAsync(
                    viewModel,
                    firstTwo,
                    token));

        Assert.Equal(
            AudioLibraryBatchAppendKind.AlreadyQueued,
            duplicate.Kind);
        Assert.Equal(0, duplicate.AddedCount);
        Assert.Equal(2, duplicate.DuplicateCount);
        Assert.False(duplicate.QueueWasEmpty);
        Assert.Equal(
            string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiStringTestData.Library().Get(
                    UiTextKey.AudioBatchAppendAlreadyQueuedFormat),
                2),
            duplicate.Message);
        Assert.Equal(fullRevision, session.GetState().QueueRevision);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);

        AudioLibraryBatchAppendResult mixed =
            Assert.IsType<AudioLibraryBatchAppendResult>(
                await AppendBatchAsync(
                    viewModel,
                    [
                        new(
                            second.Card.Id,
                            second.Card.MetadataVersion,
                            1),
                        new(
                            third.Card.Id,
                            third.Card.MetadataVersion,
                            2)
                    ],
                    token));

        Assert.Equal(AudioLibraryBatchAppendKind.Added, mixed.Kind);
        Assert.Equal(1, mixed.AddedCount);
        Assert.Equal(1, mixed.DuplicateCount);
        Assert.False(mixed.QueueWasEmpty);
        Assert.Equal(
            string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiStringTestData.Library().Get(
                    UiTextKey.AudioBatchAppendAddedFormat),
                1,
                1),
            mixed.Message);
        Assert.Equal(
            [first.Card.Id, second.Card.Id, third.Card.Id],
            session.GetState().Queue.Entries
                .Select(entry => entry.EntryId));
        Assert.Equal(AudioPlaybackState.Paused, session.GetState().State);
    }

    [Fact]
    public async Task Batch_append_rejects_unavailable_or_stale_metadata_without_partial_write()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioAsset first = Asset("First Track", 831);
        AudioAsset second = Asset("Second Track", 832);
        var access = new Access(Binding());
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            access,
            player,
            store: null);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        LibraryAssetDto unavailable = second.Card with
        {
            Availability = LibraryAssetAvailability.ConfirmedMissing
        };
        viewModel.UpdateLibrarySelection(
            null,
            [first.Card, unavailable]);
        LibrarySelectionEntry[] selection =
        [
            new(first.Card.Id, first.Card.MetadataVersion, 0),
            new(second.Card.Id, second.Card.MetadataVersion, 1)
        ];

        AudioLibraryBatchAppendResult missing =
            Assert.IsType<AudioLibraryBatchAppendResult>(
                await AppendBatchAsync(
                    viewModel,
                    selection,
                    token));

        Assert.Equal(AudioLibraryBatchAppendKind.Unavailable, missing.Kind);
        Assert.Equal(0, missing.AddedCount);
        Assert.Empty(session.GetState().Queue.Entries);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioBatchAppendUnavailable),
            missing.Message);

        viewModel.UpdateLibrarySelection(
            null,
            [first.Card, second.Card]);
        AudioLibraryBatchAppendResult stale =
            Assert.IsType<AudioLibraryBatchAppendResult>(
                await AppendBatchAsync(
                    viewModel,
                    [
                        selection[0],
                        selection[1] with
                        {
                            ExpectedMetadataVersion =
                                second.Card.MetadataVersion + 1
                        }
                    ],
                    token));

        Assert.Equal(AudioLibraryBatchAppendKind.Unavailable, stale.Kind);
        Assert.Empty(session.GetState().Queue.Entries);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public async Task Batch_append_capacity_is_checked_for_the_whole_batch_without_partial_write()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioQueueEntry[] existing = Enumerable
            .Range(
                0,
                AudioPlaybackSession.MaximumQueueEntries - 1)
            .Select(_ => Entry(Guid.NewGuid()))
            .ToArray();
        var access = new Access(Binding());
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            access,
            player,
            store: null);
        await session.SetQueueAsync(
            existing,
            existing[0].EntryId,
            token);
        AudioSessionState before = session.GetState();
        AudioAsset first = Asset("First Overflow", 841);
        AudioAsset second = Asset("Second Overflow", 842);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            null,
            [first.Card, second.Card]);

        AudioLibraryBatchAppendResult full =
            Assert.IsType<AudioLibraryBatchAppendResult>(
                await AppendBatchAsync(
                    viewModel,
                    [
                        new(
                            first.Card.Id,
                            first.Card.MetadataVersion,
                            0),
                        new(
                            second.Card.Id,
                            second.Card.MetadataVersion,
                            1)
                    ],
                    token));

        AudioSessionState after = session.GetState();
        Assert.Equal(AudioLibraryBatchAppendKind.QueueFull, full.Kind);
        Assert.Equal(0, full.AddedCount);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioBatchAppendQueueFull),
            full.Message);
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            existing.Select(entry => entry.EntryId),
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(before.Queue.CurrentEntryId, after.Queue.CurrentEntryId);

        AudioQueueEntryRemovalResult removed =
            await session.RemoveQueueEntryAsync(
                existing[^1].EntryId,
                after.QueueRevision,
                token);
        Assert.Equal(
            AudioQueueEntryRemovalStatus.Removed,
            removed.Status);
        AudioLibraryBatchAppendResult retry =
            Assert.IsType<AudioLibraryBatchAppendResult>(
                await AppendBatchAsync(
                    viewModel,
                    [
                        new(
                            first.Card.Id,
                            first.Card.MetadataVersion,
                            0),
                        new(
                            second.Card.Id,
                            second.Card.MetadataVersion,
                            1)
                    ],
                    token));
        AudioSessionState retried = session.GetState();
        Assert.Equal(AudioLibraryBatchAppendKind.Added, retry.Kind);
        Assert.Equal(2, retry.AddedCount);
        Assert.Equal(0, retry.DuplicateCount);
        Assert.Equal(
            AudioPlaybackSession.MaximumQueueEntries,
            retried.Queue.Entries.Count);
        Assert.Equal(
            [first.Card.Id, second.Card.Id],
            retried.Queue.Entries
                .Skip(retried.Queue.Entries.Count - 2)
                .Select(entry => entry.EntryId));
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public async Task Batch_append_is_cancelled_by_library_activity_after_selection_capture()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioAsset first = Asset("First Activity Track", 851);
        AudioAsset second = Asset("Second Activity Track", 852);
        var access = new Access(Binding());
        var player = new Player();
        await using var session = new AudioPlaybackSession(
            access,
            player,
            store: null);
        var provider = new BlockingProvider(session);
        var notifier = new LibraryActivityNotifier();
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            provider,
            libraryActivityNotifier: notifier);
        viewModel.UpdateLibrarySelection(
            null,
            [first.Card, second.Card]);

        Task<AudioLibraryBatchAppendResult?> appending =
            viewModel.AppendLibrarySelectionToQueueAsync(
                [
                    new(
                        first.Card.Id,
                        first.Card.MetadataVersion,
                        0),
                    new(
                        second.Card.Id,
                        second.Card.MetadataVersion,
                        1)
                ],
                () => true,
                token);
        await provider.Started.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        notifier.Publish(
            LibraryActivityKind.SingleMetadataChanged,
            [first.Card.Id]);
        provider.Release();

        AudioLibraryBatchAppendResult? result =
            await appending.WaitAsync(
                TimeSpan.FromSeconds(5),
                token);

        Assert.Null(result);
        Assert.Empty(session.GetState().Queue.Entries);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public void Append_album_requires_a_complete_album_loader()
    {
        AudioAsset selected = Asset("Selected", 701);
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player(),
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));

        viewModel.UpdateLibrarySelection(
            Details(
                selected.Card,
                album: "Album A",
                albumArtist: "Album Artist A",
                track: "1",
                disc: "1"),
            [selected.Card]);

        Assert.True(viewModel.CanPlayAlbum);
        Assert.False(viewModel.CanAppendAlbum);
    }

    [Fact]
    public async Task Append_album_ignores_a_deferred_loader_after_selection_changes()
    {
        AudioAsset current = Asset("Current", 801);
        AudioAsset selected = Asset("Selected", 802);
        AudioAsset replacement = Asset("Replacement", 803);
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(current.Card),
            [current.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        player.PublishTick(TimeSpan.FromSeconds(9));
        AudioSessionState before = session.GetState();
        var loaderStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLoader = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int albumLoadCalls = 0;
        viewModel.UpdateLibrarySelection(
            Details(
                selected.Card,
                album: "Album A",
                albumArtist: "Album Artist A",
                track: "1",
                disc: "1"),
            [selected.Card],
            completeAlbumItemsLoader: async cancellationToken =>
            {
                albumLoadCalls += 1;
                loaderStarted.TrySetResult();
                await releaseLoader.Task.WaitAsync(cancellationToken);
                return [selected.Card];
            });

        Task append =
            viewModel.AppendAlbumCommand.ExecuteAsync(null);
        await loaderStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        viewModel.UpdateLibrarySelection(
            Details(replacement.Card),
            [replacement.Card]);
        releaseLoader.TrySetResult();
        await append.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        AudioSessionState after = session.GetState();
        Assert.Equal(1, albumLoadCalls);
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            before.Queue.Entries.Select(entry => entry.EntryId),
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(
            before.Queue.CurrentEntryId,
            after.Queue.CurrentEntryId);
        Assert.Equal(before.State, after.State);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(string.Empty, viewModel.StatusMessage);
    }

    [Fact]
    public async Task Append_album_keeps_the_queue_when_selected_metadata_changes()
    {
        AudioAsset current = Asset("Current", 901);
        AudioAsset selected = Asset("Selected", 902);
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(current.Card),
            [current.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        player.PublishTick(TimeSpan.FromSeconds(11));
        AudioSessionState before = session.GetState();
        LibraryAssetDto changed = selected.Card with
        {
            MetadataVersion = selected.Card.MetadataVersion + 1,
            AudioMetadata = Details(
                selected.Card,
                album: "Album A",
                albumArtist: "Album Artist A",
                track: "1",
                disc: "1").AudioMetadata
        };
        viewModel.UpdateLibrarySelection(
            Details(
                selected.Card,
                album: "Album A",
                albumArtist: "Album Artist A",
                track: "1",
                disc: "1"),
            [selected.Card],
            completeAlbumItemsLoader: _ =>
                Task.FromResult<IReadOnlyList<LibraryAssetDto>>(
                    [changed]));

        await viewModel.AppendAlbumCommand.ExecuteAsync(null);

        AudioSessionState after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            before.Queue.Entries.Select(entry => entry.EntryId),
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(before.Queue.CurrentEntryId, after.Queue.CurrentEntryId);
        Assert.Equal(before.State, after.State);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioAppendAlbumUnavailable),
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Append_album_rejects_the_entire_batch_when_capacity_is_insufficient()
    {
        AudioAsset selected = Asset("Selected", 1001);
        AudioAsset second = Asset("Second", 1002);
        AudioAsset third = Asset("Third", 1003);
        LibraryAssetDto TrackCard(
            AudioAsset asset,
            string track) =>
            asset.Card with
            {
                AudioMetadata = Details(
                    asset.Card,
                    album: "Album A",
                    albumArtist: "Album Artist A",
                    track: track,
                    disc: "1").AudioMetadata
            };
        AudioQueueEntry[] existing = Enumerable
            .Range(0, AudioPlaybackSession.MaximumQueueEntries - 1)
            .Select(_ => Entry(Guid.NewGuid()))
            .ToArray();
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        await session.SetQueueAsync(
            existing,
            existing[0].EntryId,
            TestContext.Current.CancellationToken);
        await session.PlayAsync(
            TestContext.Current.CancellationToken);
        player.PublishTick(TimeSpan.FromSeconds(13));
        AudioSessionState before = session.GetState();
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(
                selected.Card,
                album: "Album A",
                albumArtist: "Album Artist A",
                track: "1",
                disc: "1"),
            [selected.Card],
            completeAlbumItemsLoader: _ =>
                Task.FromResult<IReadOnlyList<LibraryAssetDto>>(
                    [
                        TrackCard(selected, "1"),
                        TrackCard(second, "2"),
                        TrackCard(third, "3")
                    ]));

        await viewModel.AppendAlbumCommand.ExecuteAsync(null);

        AudioSessionState after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            existing.Select(entry => entry.EntryId),
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(before.Queue.CurrentEntryId, after.Queue.CurrentEntryId);
        Assert.Equal(before.State, after.State);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioAppendAlbumQueueFull),
            viewModel.StatusMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Append_album_rejects_archived_selection_and_filters_inactive_members(bool selectedArchived)
    {
        var first = Asset("Selected", 620);
        var second = Asset("Also on album", 621);
        var selected = Details(first.Card, album: "Same", albumArtist: "Artist", track: "1", disc: "1");
        var original = first.Card with { AudioMetadata = selected.AudioMetadata };
        var refreshed = original with
        {
            LifecycleState = selectedArchived ? LibraryLifecycleState.Archived : LibraryLifecycleState.Active
        };
        var other = second.Card with
        {
            AudioMetadata = Details(second.Card, album: "Same", albumArtist: "Artist", track: "2", disc: "1").AudioMetadata,
            LifecycleState = selectedArchived ? LibraryLifecycleState.Active : LibraryLifecycleState.Archived
        };
        var access = new Access(Binding());
        var session = new AudioPlaybackSession(access, new Player(), store: null, shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(), UiStringTestData.Library(), new Provider(session));
        viewModel.UpdateLibrarySelection(selected, [original],
            completeAlbumItemsLoader: _ => Task.FromResult<IReadOnlyList<LibraryAssetDto>>([refreshed, other]));
        Assert.True(viewModel.CanAppendAlbum);
        await viewModel.AppendAlbumCommand.ExecuteAsync(null);

        if (selectedArchived)
        {
            Assert.Empty(session.GetState().Queue.Entries);
            Assert.Equal(UiStringTestData.Library().Get(UiTextKey.AudioAppendAlbumUnavailable),
                viewModel.StatusMessage);
        }
        else
        {
            Assert.Equal(original.Id, Assert.Single(session.GetState().Queue.Entries).EntryId);
        }
        Assert.Equal(0, access.OpenCalls);
    }

    [Theory]
    [InlineData("selection")]
    [InlineData("seal")]
    [InlineData("query")]
    [InlineData("cancel")]
    public async Task Append_album_rechecks_selection_after_waiting_for_the_session_gate(string change)
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset current = Asset("Current", 1101);
        AudioAsset selected = Asset("Selected", 1102);
        AudioAsset replacement = Asset("Replacement", 1103);
        AudioSpaceBinding binding = Binding();
        var store = new BlockingSaveStoredSession(binding);
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store,
            shuffleRandom: new Random(1));
        var currentEntry = new AudioQueueEntry(
            current.Card.Id,
            new AudioAssetReference(
                current.Card.Id,
                current.Card.MetadataVersion));
        await session.SetQueueAsync(
            [currentEntry],
            currentEntry.EntryId,
            token);
        await session.PlayAsync(token);
        player.PublishTick(TimeSpan.FromSeconds(12));
        LibraryAssetDto selectedLibraryCard = selected.Card with
        {
            AudioMetadata = Details(
                selected.Card,
                album: "Album A",
                albumArtist: "Album Artist A",
                track: "1",
                disc: "1").AudioMetadata
        };
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        bool currentQuery = true;
        viewModel.UpdateLibrarySelection(
            Details(
                selected.Card,
                album: "Album A",
                albumArtist: "Album Artist A",
                track: "1",
                disc: "1"),
            [selectedLibraryCard],
            completeLibraryItemsLoader: _ => Task.FromResult<IReadOnlyList<LibraryAssetDto>>([selectedLibraryCard]),
            completeAlbumItemsLoader: _ => Task.FromResult<IReadOnlyList<LibraryAssetDto>>([selectedLibraryCard]),
            completeLibraryItemsCurrent: () => Volatile.Read(ref currentQuery));
        store.BlockSaves = true;
        Task flush = session.FlushAsync(token);
        await store.SaveStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        AudioSessionState before = session.GetState();
        int openCalls = access.OpenCalls;
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;

        Task append;
        try
        {
            append = viewModel.AppendAlbumCommand.ExecuteAsync(null);
            Assert.False(append.IsCompleted);
            switch (change)
            {
                case "selection":
                    viewModel.UpdateLibrarySelection(Details(replacement.Card), [replacement.Card]);
                    break;
                case "seal":
                    viewModel.SealTransportPresentation();
                    break;
                case "query":
                    Volatile.Write(ref currentQuery, false);
                    break;
                case "cancel":
                    viewModel.AppendAlbumCommand.Cancel();
                    break;
            }
        }
        finally
        {
            store.ReleaseSave.TrySetResult();
        }
        await Task.WhenAll(flush, append).WaitAsync(
            TimeSpan.FromSeconds(5),
            token);

        AudioSessionState after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            before.Queue.Entries.Select(entry => entry.EntryId),
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(before.Queue.CurrentEntryId, after.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(openCalls, access.OpenCalls);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(0, player.StopCalls);
        Assert.False(Assert.Single(access.Leases).Disposed);
        if (change == "selection")
            Assert.Equal(string.Empty, viewModel.StatusMessage);
        if (change == "seal")
        {
            Assert.False(viewModel.CanAppendAlbum);
            await viewModel.AppendAlbumCommand.ExecuteAsync(null);
            Assert.Equal(before.QueueRevision, session.GetState().QueueRevision);
        }
    }

    [Fact]
    public async Task Append_album_keeps_an_admitted_write_but_does_not_report_success_after_sealing()
    {
        var token = TestContext.Current.CancellationToken;
        var first = Asset("Album track", 623);
        var details = Details(first.Card, album: "Album", albumArtist: "Artist", track: "1", disc: "1");
        var card = first.Card with { AudioMetadata = details.AudioMetadata };
        var binding = Binding();
        var store = new BlockingSaveStoredSession(binding);
        var session = new AudioPlaybackSession(new Access(binding), new Player(), store, shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(), UiStringTestData.Library(), new Provider(session));
        viewModel.UpdateLibrarySelection(details, [card],
            completeAlbumItemsLoader: _ => Task.FromResult<IReadOnlyList<LibraryAssetDto>>([card]));
        store.BlockSaves = true;
        Task append = viewModel.AppendAlbumCommand.ExecuteAsync(null);
        try
        {
            await store.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Equal(card.Id, Assert.Single(session.GetState().Queue.Entries).EntryId);
            viewModel.SealTransportPresentation();
        }
        finally
        {
            store.ReleaseSave.TrySetResult();
        }
        await append.WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal(card.Id, Assert.Single(session.GetState().Queue.Entries).EntryId);
        Assert.DoesNotContain(string.Format(System.Globalization.CultureInfo.CurrentCulture,
            UiStringTestData.Library().Get(UiTextKey.AudioAppendAlbumAddedFormat), 1),
            viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Append_album_reports_added_count_with_a_persistence_conflict()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset current = Asset("Current", 1201);
        AudioAsset selected = Asset("Selected", 1202);
        AudioSpaceBinding binding = Binding();
        var store = new BlockingSaveStoredSession(binding);
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store,
            shuffleRandom: new Random(1));
        var currentEntry = new AudioQueueEntry(
            current.Card.Id,
            new AudioAssetReference(
                current.Card.Id,
                current.Card.MetadataVersion));
        await session.SetQueueAsync(
            [currentEntry],
            currentEntry.EntryId,
            token);
        await session.PlayAsync(token);
        player.PublishTick(TimeSpan.FromSeconds(14));
        LibraryAssetDto selectedLibraryCard = selected.Card with
        {
            AudioMetadata = Details(
                selected.Card,
                album: "Album A",
                albumArtist: "Album Artist A",
                track: "1",
                disc: "1").AudioMetadata
        };
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(
                selected.Card,
                album: "Album A",
                albumArtist: "Album Artist A",
                track: "1",
                disc: "1"),
            [selectedLibraryCard],
            completeAlbumItemsLoader: _ =>
                Task.FromResult<IReadOnlyList<LibraryAssetDto>>(
                    [selectedLibraryCard]));
        store.ConflictNextSave = true;

        await viewModel.AppendAlbumCommand.ExecuteAsync(null);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            [current.Card.Id, selected.Card.Id],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(current.Card.Id, state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, state.State);
        Assert.Equal(TimeSpan.FromSeconds(14), state.Position);
        Assert.Equal(
            AudioPersistenceStatus.Conflict,
            state.Persistence);
        Assert.Contains(
            string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiStringTestData.Library().Get(
                    UiTextKey.AudioAppendAlbumAddedFormat),
                1),
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            UiStringTestData.Library().Get(
                UiTextKey.AudioPersistenceConflict),
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(1, player.PlayCalls);
        Assert.Equal(0, player.StopCalls);

        await viewModel.AppendAlbumCommand.ExecuteAsync(null);

        Assert.Equal(2, session.GetState().Queue.Entries.Count);
        Assert.Contains(
            UiStringTestData.Library().Get(
                UiTextKey.AudioAppendAlbumAlreadyQueued),
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            UiStringTestData.Library().Get(
                UiTextKey.AudioPersistenceConflict),
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(1, player.PlayCalls);
        Assert.Equal(0, player.StopCalls);
    }

    [Fact]
    public async Task Album_playback_keeps_existing_queue_when_result_is_untrusted()
    {
        AudioAsset existing = Asset("Existing", 501);
        AudioAsset selected = Asset("Selected", 502);
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player(),
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(existing.Card),
            [existing.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        Guid[] original = session.GetState().Queue.Entries
            .Select(entry => entry.EntryId)
            .ToArray();

        viewModel.UpdateLibrarySelection(
            Details(
                selected.Card,
                artist: "Album Artist A",
                album: "Album A",
                albumArtist: "Album Artist A",
                track: "2",
                disc: "1"),
            [selected.Card],
            completeAlbumItemsLoader: _ =>
                Task.FromResult<IReadOnlyList<LibraryAssetDto>>(
                    [existing.Card]));

        Assert.True(viewModel.CanPlayAlbum);
        await viewModel.PlayAlbumCommand.ExecuteAsync(null);

        Assert.Equal(
            original,
            session.GetState().Queue.Entries
                .Select(entry => entry.EntryId));
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioPlayAlbumUnavailable),
            viewModel.StatusMessage);
    }

    [Theory]
    [InlineData(false, "provider")]
    [InlineData(true, "provider")]
    [InlineData(false, "beforeQueue")]
    [InlineData(true, "beforeQueue")]
    [InlineData(false, "afterQueue")]
    [InlineData(true, "afterQueue")]
    public async Task Library_play_request_never_borrows_a_new_selection_or_starts_after_a_late_change(
        bool album, string stage)
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding();
        var player = new Player();
        var access = new Access(binding);
        var store = new BlockingSaveStoredSession(binding);
        await using var session = new AudioPlaybackSession(access, player, store);
        var original = Entry(Guid.NewGuid());
        await session.SetQueueAsync([original], original.EntryId, token);
        var provider = new BlockingProvider(session);
        if (stage != "provider")
            provider.Release();
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(), UiStringTestData.Library(), provider);
        var first = Asset("Same name", 1271).Card;
        var second = Asset("Same name", 1272).Card;
        void Select(LibraryAssetDto card)
        {
            var details = Details(card, album: "Album", albumArtist: "Artist", track: "1", disc: "1");
            var item = card with { AudioMetadata = details.AudioMetadata };
            viewModel.UpdateLibrarySelection(details, [item],
                completeLibraryItemsLoader: _ => Task.FromResult<IReadOnlyList<LibraryAssetDto>>([item]),
                completeAlbumItemsLoader: _ => Task.FromResult<IReadOnlyList<LibraryAssetDto>>([item]));
        }

        Select(first);
        var command = album ? viewModel.PlayAlbumCommand : viewModel.PlaySelectedCommand;
        Assert.True(command.CanExecute(null));
        var before = session.GetState();
        store.BlockSaves = stage != "provider";
        Task wait = stage == "beforeQueue" ? session.FlushAsync(token) : Task.CompletedTask;
        Task request;
        try
        {
            if (stage == "beforeQueue")
                await store.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            request = command.ExecuteAsync(null);
            if (stage == "provider")
                await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            if (stage == "afterQueue")
                await store.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.False(request.IsCompleted);
            Select(second);
        }
        finally
        {
            provider.Release();
            store.ReleaseSave.TrySetResult();
        }

        await Task.WhenAll(wait, request).WaitAsync(TimeSpan.FromSeconds(5), token);
        var after = session.GetState();
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PlayCalls);
        Assert.Equal(stage == "afterQueue" ? first.Id : original.EntryId,
            Assert.Single(after.Queue.Entries).EntryId);
        Assert.Equal(before.QueueRevision + (stage == "afterQueue" ? 1 : 0), after.QueueRevision);
        viewModel.SetTransportStatus("Refresh");
        Assert.Contains(UiStringTestData.Library().Get(UiTextKey.AudioLibraryPlaySuperseded),
            viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(AudioPlaybackState.Paused, after.State);

        Assert.True(command.CanExecute(null));
        await command.ExecuteAsync(null);
        Assert.Equal(second.Id, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(1, player.PlayCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Refreshed_library_play_request_rejects_a_now_missing_track_before_replacement(bool album)
    {
        var token = TestContext.Current.CancellationToken;
        var card = Asset("Track", 1273).Card;
        var details = Details(card, album: "Album", albumArtist: "Artist", track: "1", disc: "1");
        var candidate = card with
        {
            AudioMetadata = details.AudioMetadata,
            Availability = LibraryAssetAvailability.ConfirmedMissing
        };
        var access = new Access(Binding());
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        var original = Entry(Guid.NewGuid());
        await session.SetQueueAsync([original], original.EntryId, token);
        var strings = UiStringTestData.FromResources("zh-Hans");
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(), strings, new Provider(session));
        Task<IReadOnlyList<LibraryAssetDto>> Load(CancellationToken _) =>
            Task.FromResult<IReadOnlyList<LibraryAssetDto>>([candidate]);
        viewModel.UpdateLibrarySelection(details, [card], Load, Load);

        var command = album ? viewModel.PlayAlbumCommand : viewModel.PlaySelectedCommand;
        await command.ExecuteAsync(null);
        Assert.Equal(original, Assert.Single(session.GetState().Queue.Entries));
        Assert.Equal(0, access.OpenCalls);
        Assert.Contains(strings.Get(album ? UiTextKey.AudioSourceUnavailable : UiTextKey.AudioSourceChanged),
            viewModel.StatusMessage, StringComparison.Ordinal);

        candidate = candidate with { Availability = LibraryAssetAvailability.Available };
        await command.ExecuteAsync(null);
        Assert.Equal(card.Id, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(1, player.PlayCalls);
    }

    [Fact]
    public async Task Album_source_failure_after_queue_replacement_never_reports_the_old_queue_was_kept()
    {
        var token = TestContext.Current.CancellationToken;
        var card = Asset("Track", 1274).Card;
        var details = Details(card, album: "Album", albumArtist: "Artist", track: "1", disc: "1");
        var access = new Access(Binding()) { SourceUnavailable = true };
        var player = new Player();
        await using var session = new AudioPlaybackSession(access, player);
        var original = Entry(Guid.NewGuid());
        await session.SetQueueAsync([original], original.EntryId, token);
        var strings = UiStringTestData.FromResources("en-US");
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(), strings, new Provider(session));
        viewModel.UpdateLibrarySelection(details, [card]);

        await viewModel.PlayAlbumCommand.ExecuteAsync(null);
        Assert.Equal(card.Id, Assert.Single(session.GetState().Queue.Entries).EntryId);
        Assert.Equal(0, player.PlayCalls);
        Assert.DoesNotContain(strings.Get(UiTextKey.AudioPlayAlbumUnavailable),
            viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains(strings.Get(UiTextKey.AudioSourceUnavailable),
            viewModel.StatusMessage, StringComparison.Ordinal);

        access.SourceUnavailable = false;
        await viewModel.PlayAlbumCommand.ExecuteAsync(null);
        Assert.Equal(1, player.PlayCalls);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
    }

    [Fact]
    public async Task Deferred_library_queue_loader_cannot_publish_after_selection_changes()
    {
        AudioAsset first = Asset("First page track", 1);
        AudioAsset second = Asset("Second page track", 2);
        AudioAsset replacement = Asset("Replacement track", 3);
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player(),
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        var loaderStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLoader = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        viewModel.UpdateLibrarySelection(
            Details(first.Card),
            [first.Card],
            async cancellationToken =>
            {
                loaderStarted.TrySetResult();
                await releaseLoader.Task.WaitAsync(cancellationToken);
                return [first.Card, second.Card];
            });

        Task play = viewModel.PlaySelectedCommand.ExecuteAsync(null);
        await loaderStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        viewModel.UpdateLibrarySelection(
            Details(replacement.Card),
            [replacement.Card]);
        releaseLoader.TrySetResult();
        await play.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Empty(session.GetState().Queue.Entries);
        Assert.True(viewModel.CanPlaySelected);
        Assert.Equal("Replacement track", viewModel.SelectedTitle);
    }

    [Fact]
    public async Task Validated_library_queue_is_rechecked_inside_the_session_gate()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset current = Asset("Current playing track", 1201);
        AudioAsset selected = Asset("Selected page track", 1202);
        AudioAsset second = Asset("Second page track", 1203);
        AudioAsset replacement = Asset("Replacement track", 1204);
        AudioSpaceBinding binding = Binding();
        var store = new BlockingSaveStoredSession(binding);
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store,
            shuffleRandom: new Random(1));
        var currentEntry = new AudioQueueEntry(
            current.Card.Id,
            new AudioAssetReference(
                current.Card.Id,
                current.Card.MetadataVersion));
        await session.SetQueueAsync(
            [currentEntry],
            currentEntry.EntryId,
            token);
        await session.PlayAsync(token);
        player.PublishTick(TimeSpan.FromSeconds(12));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        int currentChecks = 0;
        int selectionStillCurrent = 1;
        var firstCurrentCheckPassed = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        viewModel.UpdateLibrarySelection(
            Details(selected.Card),
            [selected.Card],
            completeLibraryItemsLoader: _ =>
                Task.FromResult<IReadOnlyList<LibraryAssetDto>>(
                    [selected.Card, second.Card]),
            completeLibraryItemsCurrent: () =>
            {
                int check = Interlocked.Increment(ref currentChecks);
                if (check == 1)
                    firstCurrentCheckPassed.TrySetResult();
                return check == 1
                    || Volatile.Read(ref selectionStillCurrent) == 1;
            });

        store.BlockSaves = true;
        Task flush = session.FlushAsync(token);
        await store.SaveStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        AudioSessionState before = session.GetState();
        int openCalls = access.OpenCalls;
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        int stopCalls = player.StopCalls;

        Task playSelected =
            viewModel.PlaySelectedCommand.ExecuteAsync(null);
        await firstCurrentCheckPassed.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        Assert.False(playSelected.IsCompleted);

        Volatile.Write(ref selectionStillCurrent, 0);
        viewModel.UpdateLibrarySelection(
            Details(replacement.Card),
            [replacement.Card]);
        store.ReleaseSave.TrySetResult();
        await Task.WhenAll(flush, playSelected).WaitAsync(
            TimeSpan.FromSeconds(5),
            token);

        AudioSessionState after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(
            before.Queue.Entries.Select(entry => entry.EntryId),
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(
            before.Queue.CurrentEntryId,
            after.Queue.CurrentEntryId);
        Assert.Equal(before.State, after.State);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(openCalls, access.OpenCalls);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(stopCalls, player.StopCalls);
        Assert.True(viewModel.CanPlaySelected);
        Assert.Equal("Replacement track", viewModel.SelectedTitle);
    }

    [Fact]
    public async Task Deferred_library_queue_loader_preserves_existing_queue_when_selected_version_changes()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset selected = Asset("Selected track", 1);
        LibraryAssetDto updated = selected.Card with { MetadataVersion = 2 };
        AudioAsset existing = Asset("Existing queue track", 9);
        var existingEntry = new AudioQueueEntry(
            existing.Card.Id,
            new AudioAssetReference(
                existing.Card.Id,
                existing.Card.MetadataVersion));
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        await session.SetQueueAsync(
            [existingEntry],
            existingEntry.EntryId,
            token);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));

        viewModel.UpdateLibrarySelection(
            Details(selected.Card),
            [selected.Card],
            _ => Task.FromResult<IReadOnlyList<LibraryAssetDto>>(
                [updated]));

        await viewModel.PlaySelectedCommand.ExecuteAsync(null);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            [existingEntry.EntryId],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(
            existing.Card.MetadataVersion,
            state.Queue.Entries[0].Asset.ExpectedMetadataVersion);
        Assert.Equal(existingEntry.EntryId, state.Queue.CurrentEntryId);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(
            UiStringTestData.Library().Get(UiTextKey.AudioSourceChanged),
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Deferred_library_queue_loader_preserves_existing_queue_when_selected_disappears()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset selected = Asset("Selected track", 1);
        AudioAsset existing = Asset("Existing queue track", 9);
        var existingEntry = new AudioQueueEntry(
            existing.Card.Id,
            new AudioAssetReference(
                existing.Card.Id,
                existing.Card.MetadataVersion));
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        await session.SetQueueAsync(
            [existingEntry],
            existingEntry.EntryId,
            token);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));

        viewModel.UpdateLibrarySelection(
            Details(selected.Card),
            [selected.Card],
            _ => Task.FromResult<IReadOnlyList<LibraryAssetDto>>([]));

        await viewModel.PlaySelectedCommand.ExecuteAsync(null);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            [existingEntry.EntryId],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(existingEntry.EntryId, state.Queue.CurrentEntryId);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(
            UiStringTestData.Library().Get(UiTextKey.AudioSourceChanged),
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Transport_and_queue_edits_always_update_the_application_session()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset cardA = Asset("First track", 1);
        AudioAsset cardB = Asset("Second track", 2);
        var cards = new[] { cardA.Card, cardB.Card };
        var session = new AudioPlaybackSession(
            new Access(Binding()), new Player(), store: null, shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(Details(cardA.Card), cards);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);

        await viewModel.NextAsync(token);
        await viewModel.CycleRepeatAsync(token);
        await viewModel.PreviousAsync(token);
        Assert.Equal(cardA.Card.Id, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(AudioRepeatMode.All, session.GetState().Queue.RepeatMode);

        await viewModel.MoveQueueEntryAsync(cardB.Card.Id, -1, token);
        Assert.Equal(cardA.Card.Id, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(
            cardB.Card.Id,
            session.GetState().Queue.Entries[0].EntryId);

        await viewModel.RemoveQueueEntryAsync(cardA.Card.Id, token);
        Assert.Single(session.GetState().Queue.Entries);
        Assert.Equal(
            cardB.Card.Id,
            session.GetState().Queue.CurrentEntryId);

        await viewModel.ToggleShuffleAsync(token);
        Assert.True(session.GetState().Queue.Shuffle);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pending_queue_step_cannot_replace_an_append_or_edit_a_sealed_player(bool seal)
    {
        var token = TestContext.Current.CancellationToken;
        var current = Asset("Current", 1251);
        var other = Asset("Other", 1252);
        var appended = Entry(Guid.NewGuid());
        var binding = Binding();
        var access = new Access(binding);
        var player = new Player();
        var store = new BlockingSaveStoredSession(binding);
        var session = new AudioPlaybackSession(access, player, store, shuffleRandom: new Random(1));
        var strings = UiStringTestData.Library();
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(), strings, new Provider(session));
        viewModel.UpdateLibrarySelection(Details(current.Card), [current.Card, other.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        player.PublishTick(TimeSpan.FromSeconds(14));
        var before = session.GetState();
        store.BlockSaves = true;
        Task flush = session.FlushAsync(token);
        await store.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Task change;
        Task move;
        try
        {
            change = seal
                ? Task.CompletedTask
                : session.AppendQueueEntriesAsync([appended], token);
            move = viewModel.MoveQueueEntryAsync(other.Card.Id, -1, token);
            Assert.False(move.IsCompleted);
            if (seal)
                viewModel.SealTransportPresentation();
        }
        finally
        {
            store.ReleaseSave.TrySetResult();
        }
        await Task.WhenAll(flush, change, move).WaitAsync(TimeSpan.FromSeconds(5), token);

        var after = session.GetState();
        Assert.Equal(before.QueueRevision + (seal ? 0 : 1), after.QueueRevision);
        Assert.Equal(before.Queue.Entries, after.Queue.Entries.Take(2));
        Assert.Equal(before.Queue.CurrentEntryId, after.Queue.CurrentEntryId);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(0, player.StopCalls);
        Assert.False(Assert.Single(access.Leases).Disposed);
        if (seal)
            return;

        Assert.Equal(appended, after.Queue.Entries[2]);
        viewModel.SetTransportStatus("Refresh before retry");
        Assert.Contains(strings.Get(UiTextKey.AudioQueueEditSuperseded),
            viewModel.StatusMessage, StringComparison.Ordinal);
        await viewModel.MoveQueueEntryAsync(other.Card.Id, -1, token);
        Assert.Equal([other.Card.Id, current.Card.Id, appended.EntryId],
            session.GetState().Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(before.Position, session.GetState().Position);
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("en-US")]
    public async Task Queue_step_requires_the_displayed_row_and_reports_the_visible_position(string language)
    {
        var token = TestContext.Current.CancellationToken;
        var current = Asset("Repeated name", 1253);
        var other = Asset("Repeated name", 1254);
        var third = Asset("Third", 1255);
        var player = new Player();
        var access = new Access(Binding());
        var session = new AudioPlaybackSession(access, player, store: null, shuffleRandom: new Random(3));
        var strings = UiStringTestData.FromResources(language);
        var viewModel = new AudioPlayerViewModel(new ImmediateDispatcher(), strings, new Provider(session));

        await viewModel.MoveQueueEntryAsync(other.Card.Id, -1, token);
        Assert.Empty(viewModel.QueueRows);
        Assert.Equal(0, access.OpenCalls);
        viewModel.UpdateLibrarySelection(Details(current.Card), [current.Card, other.Card, third.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        await viewModel.ToggleShuffleAsync(token);
        var before = session.GetState();
        var row = viewModel.QueueRows[1];

        await viewModel.MoveQueueEntryAsync(row with { }, -1, token);
        await viewModel.MoveQueueEntryAsync(row, 2, token);
        await viewModel.MoveQueueEntryAsync(viewModel.QueueRows[0], -1, token);
        Assert.Equal(before.QueueRevision, session.GetState().QueueRevision);

        await viewModel.MoveQueueEntryAsync(row, 1, token);
        await viewModel.MoveQueueEntryAsync(row, -1, token);
        viewModel.SetTransportStatus("Refresh");
        var after = session.GetState();
        Assert.Equal(before.QueueRevision + 1, after.QueueRevision);
        Assert.Equal([current.Card.Id, third.Card.Id, other.Card.Id],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(before.Queue.PlaybackOrder, after.Queue.PlaybackOrder);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
        Assert.Contains(string.Format(System.Globalization.CultureInfo.CurrentCulture,
            strings.Get(UiTextKey.AudioQueueMovedToPositionFormat), row.Title, 3),
            viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains(strings.Get(UiTextKey.AudioQueueMoveShuffleNotice),
            viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task
        Queue_boundary_commands_move_by_entry_id_without_interrupting_playback()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset cardA = Asset("Boundary A", 1);
        AudioAsset cardB = Asset("Boundary B", 2);
        AudioAsset cardC = Asset("Boundary C", 3);
        var cards =
            new[] { cardA.Card, cardB.Card, cardC.Card };
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(2));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(cardA.Card),
            cards);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 3,
            token);
        player.PublishTick(TimeSpan.FromSeconds(17));
        AudioQueueRow rowC = Assert.Single(
            viewModel.QueueRows,
            row => row.EntryId == cardC.Card.Id);
        int openCalls = access.OpenCalls;
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        int stopCalls = player.StopCalls;

        await viewModel.MoveQueueEntryToBoundaryAsync(
            rowC,
            AudioQueueBoundary.Start,
            token);

        AudioSessionState moved = session.GetState();
        Assert.Equal(
            [cardC.Card.Id, cardA.Card.Id, cardB.Card.Id],
            moved.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(cardA.Card.Id, moved.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, moved.State);
        Assert.Equal(TimeSpan.FromSeconds(17), moved.Position);
        Assert.Equal(openCalls, access.OpenCalls);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(stopCalls, player.StopCalls);
        Assert.Equal(
            [cardC.Card.Id, cardA.Card.Id, cardB.Card.Id],
            viewModel.QueueRows.Select(row => row.EntryId));
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.QueueRows[0].MoveToStartVisibility);
        Assert.Equal(
            Visibility.Visible,
            viewModel.QueueRows[0].MoveToEndVisibility);
        Assert.Contains(
            cardC.Card.Id.ToString("D"),
            viewModel.QueueRows[0].MoveToStartName,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task
        Queue_boundary_command_rejects_a_stale_row_and_keeps_shuffle_order()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset cardA = Asset("Shuffle A", 11);
        AudioAsset cardB = Asset("Shuffle B", 12);
        AudioAsset cardC = Asset("Shuffle C", 13);
        var cards =
            new[] { cardA.Card, cardB.Card, cardC.Card };
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player,
            store: null,
            shuffleRandom: new Random(3));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(cardA.Card),
            cards);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 3,
            token);
        await viewModel.ToggleShuffleAsync(token);
        IReadOnlyList<Guid> shuffledOrder =
            session.GetState().Queue.PlaybackOrder
            ?? [];
        AudioQueueRow rowA = Assert.Single(
            viewModel.QueueRows,
            row => row.EntryId == cardA.Card.Id);

        await viewModel.MoveQueueEntryToBoundaryAsync(
            rowA,
            AudioQueueBoundary.End,
            token);

        AudioSessionState shuffled = session.GetState();
        Assert.True(shuffled.Queue.Shuffle);
        Assert.Equal(
            shuffledOrder,
            shuffled.Queue.PlaybackOrder);
        Assert.Equal(cardA.Card.Id, shuffled.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, shuffled.State);
        Assert.Contains(
            UiStringTestData.Library().Get(
                UiTextKey.AudioQueueMoveShuffleNotice),
            viewModel.StatusMessage,
            StringComparison.Ordinal);

        AudioQueueRow staleRow = Assert.Single(
            viewModel.QueueRows,
            row => row.EntryId == cardA.Card.Id);
        AudioQueueEntry replacement = new(
            cardB.Card.Id,
            new AudioAssetReference(
                cardB.Card.Id,
                cardB.Card.MetadataVersion));
        await session.SetQueueAsync(
            [
                replacement,
                new AudioQueueEntry(
                    cardA.Card.Id,
                    new AudioAssetReference(
                        cardA.Card.Id,
                        cardA.Card.MetadataVersion))
            ],
            replacement.EntryId,
            token);
        IReadOnlyList<Guid> changed =
            session.GetState().Queue.Entries
                .Select(entry => entry.EntryId)
                .ToArray();

        await viewModel.MoveQueueEntryToBoundaryAsync(
            staleRow,
            AudioQueueBoundary.Start,
            token);

        Assert.Equal(
            changed,
            session.GetState().Queue.Entries
                .Select(entry => entry.EntryId));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task
        Queue_boundary_move_preserves_memory_while_reporting_a_save_failure(
            bool conflict, bool singleStep)
    {
        var token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding();
        AudioAsset cardA = Asset("Persist A", 21);
        AudioAsset cardB = Asset("Persist B", 22);
        AudioAsset cardC = Asset("Persist C", 23);
        var store = new MutableStoredSession(binding);
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            store);
        await session.SetQueueAsync(
            [
                new(
                    cardA.Card.Id,
                    new AudioAssetReference(
                        cardA.Card.Id,
                        cardA.Card.MetadataVersion)),
                new(
                    cardB.Card.Id,
                    new AudioAssetReference(
                        cardB.Card.Id,
                        cardB.Card.MetadataVersion)),
                new(
                    cardC.Card.Id,
                    new AudioAssetReference(
                        cardC.Card.Id,
                        cardC.Card.MetadataVersion))
            ],
            cardA.Card.Id,
            token);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 3,
            token);
        AudioQueueRow rowC = Assert.Single(
            viewModel.QueueRows,
            row => row.EntryId == cardC.Card.Id);
        store.ConflictNextSave = conflict;
        store.FailNextSave = !conflict;

        if (singleStep)
            await viewModel.MoveQueueEntryAsync(rowC, -1, token);
        else
            await viewModel.MoveQueueEntryToBoundaryAsync(rowC, AudioQueueBoundary.Start, token);

        AudioSessionState state = session.GetState();
        Guid[] expected = singleStep
            ? [cardA.Card.Id, cardC.Card.Id, cardB.Card.Id]
            : [cardC.Card.Id, cardA.Card.Id, cardB.Card.Id];
        Assert.Equal(expected, state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(
            conflict
                ? AudioPersistenceStatus.Conflict
                : AudioPersistenceStatus.Failed,
            state.Persistence);
        Assert.Contains(
            singleStep ? "移到可见队列的第 2 首。" : "移到当前可见队列的队首。",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            UiStringTestData.Library().Get(
                conflict
                    ? UiTextKey.AudioPersistenceConflict
                    : UiTextKey.AudioPersistenceFailed),
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Queue_heading_tracks_selection_reorder_remove_and_clear_by_entry_id()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset cardA = Asset("Same title", 1);
        AudioAsset cardB = Asset("Same title", 2);
        AudioAsset cardC = Asset("Same title", 3);
        var cards = new[] { cardA.Card, cardB.Card, cardC.Card };
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player(),
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.FromResources("zh-Hans"),
            new Provider(session));

        Assert.Equal("播放队列 · 0 首", viewModel.QueueHeading);
        viewModel.UpdateLibrarySelection(Details(cardB.Card), cards);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => viewModel.QueueHeading == "播放队列 · 第 2/3 首",
            token);

        await viewModel.MoveQueueEntryAsync(cardB.Card.Id, -1, token);
        await WaitUntilAsync(
            () => viewModel.QueueHeading == "播放队列 · 第 1/3 首",
            token);

        await viewModel.RemoveQueueEntryAsync(cardA.Card.Id, token);
        await WaitUntilAsync(
            () => viewModel.QueueHeading == "播放队列 · 第 1/2 首",
            token);

        await viewModel.ClearQueueCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => viewModel.QueueHeading == "播放队列 · 0 首",
            token);
        Assert.Empty(viewModel.QueueRows);
    }

    [Fact]
    public void Queue_removal_undo_resources_are_bilingual()
    {
        var chinese = UiStringTestData.FromResources(
            "zh-Hans",
            UiTextKey.AudioUndoRemoveQueueEntry,
            UiTextKey.AudioQueueEntryRemovedFormat,
            UiTextKey.AudioQueueEntryRemovalUndoUnavailable);
        var english = UiStringTestData.FromResources(
            "en-US",
            UiTextKey.AudioUndoRemoveQueueEntry,
            UiTextKey.AudioQueueEntryRemovedFormat,
            UiTextKey.AudioQueueEntryRemovalUndoUnavailable);

        Assert.Equal(
            "撤销移除",
            chinese.Get(UiTextKey.AudioUndoRemoveQueueEntry));
        Assert.Equal(
            "Undo remove",
            english.Get(UiTextKey.AudioUndoRemoveQueueEntry));
        Assert.Contains(
            "已从播放队列移除",
            chinese.Get(UiTextKey.AudioQueueEntryRemovedFormat),
            StringComparison.Ordinal);
        Assert.Contains(
            "Removed",
            english.Get(UiTextKey.AudioQueueEntryRemovedFormat),
            StringComparison.Ordinal);
        Assert.Contains(
            "无法再撤销",
            chinese.Get(
                UiTextKey.AudioQueueEntryRemovalUndoUnavailable),
            StringComparison.Ordinal);
        Assert.Contains(
            "can no longer be undone",
            english.Get(
                UiTextKey.AudioQueueEntryRemovalUndoUnavailable),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Queue_boundary_move_resources_are_bilingual()
    {
        string[] keys =
        [
            UiTextKey.AudioMoveToStartFormat,
            UiTextKey.AudioMoveToEndFormat,
            UiTextKey.AudioQueueMovedToPositionFormat,
            UiTextKey.AudioQueueMovedToStartFormat,
            UiTextKey.AudioQueueMovedToEndFormat,
            UiTextKey.AudioQueueAlreadyAtStart,
            UiTextKey.AudioQueueAlreadyAtEnd,
            UiTextKey.AudioQueueMoveUnavailable,
            UiTextKey.AudioQueueMoveShuffleNotice
        ];
        var chinese = UiStringTestData.FromResources(
            "zh-Hans",
            keys);
        var english = UiStringTestData.FromResources(
            "en-US",
            keys);

        Assert.All(
            keys,
            key =>
            {
                Assert.False(string.IsNullOrWhiteSpace(
                    chinese.Get(key)));
                Assert.False(string.IsNullOrWhiteSpace(
                    english.Get(key)));
            });
    }

    [Fact]
    public async Task Clicking_a_stale_queue_cannot_play_a_reused_entry_id_before_the_list_refreshes()
    {
        var token = TestContext.Current.CancellationToken;
        var access = new Access(Binding());
        var player = new Player();
        var dispatcher = new ControlledDispatcher();
        var session = new AudioPlaybackSession(access, player, store: null);
        var first = Entry(Guid.NewGuid());
        var second = Entry(Guid.NewGuid());
        var replacement = new AudioQueueEntry(second.EntryId, new AudioAssetReference(Guid.NewGuid(), 4));
        await session.SetQueueAsync([first, second], first.EntryId, token);
        var strings = UiStringTestData.Library();
        var viewModel = new AudioPlayerViewModel(dispatcher, strings, new Provider(session));
        await viewModel.InitializeAsync(token);
        await viewModel.TogglePlayPauseAsync(token);
        dispatcher.Drain();
        var old = viewModel.QueueRows[1];

        await session.SetQueueAsync([first, replacement], first.EntryId, token);
        Assert.Same(old, viewModel.QueueRows[1]);
        var revision = session.GetState().QueueRevision;
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        await viewModel.SelectQueueEntryAsync(old, token);
        dispatcher.Drain();

        Assert.Equal(first.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(revision, session.GetState().QueueRevision);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
        Assert.Contains(strings.Get(UiTextKey.AudioQueueEditSuperseded),
            viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Queue_row_switch_keeps_transport_state_and_can_reselect_after_a_source_failure()
    {
        var token = TestContext.Current.CancellationToken;
        var first = Asset("Same", 1260);
        var second = Asset("Same", 1261);
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(access, player, store: null);
        var strings = UiStringTestData.FromResources("en-US");
        var viewModel = new AudioPlayerViewModel(new ImmediateDispatcher(), strings, new Provider(session));
        await viewModel.SelectQueueEntryAsync(first.Card.Id, token);
        Assert.Equal(0, access.OpenCalls);
        viewModel.UpdateLibrarySelection(Details(first.Card), [first.Card, second.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        var row = viewModel.QueueRows[1];

        await viewModel.SelectQueueEntryAsync(row with { }, token);
        Assert.Equal(1, access.OpenCalls);
        await viewModel.SelectQueueEntryAsync(row, token);
        Assert.Equal(second.Card.Id, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        Assert.Equal(2, access.OpenCalls);
        await viewModel.TogglePlayPauseAsync(token);
        await viewModel.SelectQueueEntryAsync(viewModel.QueueRows[0], token);
        Assert.Equal(first.Card.Id, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, session.GetState().State);
        await viewModel.SelectQueueEntryAsync(row, token);
        Assert.Equal(first.Card.Id, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(2, access.OpenCalls);
        await viewModel.TogglePlayPauseAsync(token);
        access.SourceUnavailable = true;
        await viewModel.SelectQueueEntryAsync(viewModel.QueueRows[1], token);

        Assert.Equal(second.Card.Id, session.GetState().Queue.CurrentEntryId);
        Assert.False(viewModel.CanControlCurrent);
        Assert.Contains(strings.Get(UiTextKey.AudioSourceUnavailable),
            viewModel.StatusMessage, StringComparison.Ordinal);
        access.SourceUnavailable = false;
        await viewModel.SelectQueueEntryAsync(viewModel.QueueRows[1], token);
        Assert.True(viewModel.CanControlCurrent);
        Assert.Equal(AudioPlaybackState.Paused, session.GetState().State);
        await viewModel.TogglePlayPauseAsync(token);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        Assert.Equal(second.Card.Id, session.GetState().Queue.CurrentEntryId);
    }

    [Fact]
    public async Task Pending_queue_row_switch_does_not_open_a_source_after_seal()
    {
        var token = TestContext.Current.CancellationToken;
        var first = Asset("First", 1262);
        var second = Asset("Second", 1263);
        var binding = Binding();
        var access = new Access(binding);
        var player = new Player();
        var store = new BlockingSaveStoredSession(binding);
        var session = new AudioPlaybackSession(access, player, store);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(), UiStringTestData.Library(), new Provider(session));
        viewModel.UpdateLibrarySelection(Details(first.Card), [first.Card, second.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);

        var before = session.GetState();
        store.BlockSaves = true;
        Task flush = session.FlushAsync(token);
        await store.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Task select;
        try
        {
            select = viewModel.SelectQueueEntryAsync(viewModel.QueueRows[1], token);
            Assert.False(select.IsCompleted);
            Assert.True(viewModel.IsBusy);
            await viewModel.SelectQueueEntryAsync(viewModel.QueueRows[0], token)
                .WaitAsync(TimeSpan.FromSeconds(5), token);
            viewModel.SealTransportPresentation();
        }
        finally
        {
            store.ReleaseSave.TrySetResult();
        }
        await Task.WhenAll(flush, select).WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal(before.QueueRevision, session.GetState().QueueRevision);
        Assert.Equal(first.Card.Id, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(0, player.StopCalls);
    }

    [Fact]
    public async Task Removing_an_old_or_foreign_row_cannot_delete_a_reused_entry_id()
    {
        var token = TestContext.Current.CancellationToken;
        var first = Entry(Guid.NewGuid());
        var second = Entry(Guid.NewGuid());
        var replacement = new AudioQueueEntry(second.EntryId, new AudioAssetReference(Guid.NewGuid(), 4));
        var player = new Player();
        var dispatcher = new ControlledDispatcher();
        var session = new AudioPlaybackSession(new Access(Binding()), player, store: null);
        await session.SetQueueAsync([first, second], first.EntryId, token);
        var strings = UiStringTestData.Library();
        var viewModel = new AudioPlayerViewModel(dispatcher, strings, new Provider(session));
        await viewModel.InitializeAsync(token);
        dispatcher.Drain();
        var old = viewModel.QueueRows[1];

        await session.SetQueueAsync([first, replacement], first.EntryId, token);
        Assert.Same(old, viewModel.QueueRows[1]);
        var revision = session.GetState().QueueRevision;
        await viewModel.RemoveQueueEntryAsync(old, token);
        dispatcher.Drain();
        Assert.False(viewModel.CanUndoQueueEntryRemoval);
        Assert.Contains(strings.Get(UiTextKey.AudioQueueEntryRemovalUnavailable),
            viewModel.StatusMessage, StringComparison.Ordinal);
        var row = viewModel.QueueRows[1];
        await viewModel.RemoveQueueEntryAsync(row with { }, token);
        await viewModel.RemoveQueueEntryAsync(old, token);
        Assert.Equal(revision, session.GetState().QueueRevision);
        Assert.Equal([first, replacement], session.GetState().Queue.Entries);
        await viewModel.RemoveQueueEntryAsync(row, token);
        Assert.Equal([first], session.GetState().Queue.Entries);
        Assert.True(viewModel.CanUndoQueueEntryRemoval);
        await viewModel.UndoQueueEntryRemovalCommand.ExecuteAsync(null);
        Assert.Equal([first, replacement], session.GetState().Queue.Entries);
        Assert.Equal(0, player.PlayCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Removing_or_undoing_while_waiting_for_storage_stops_at_seal(bool undo)
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding();
        var store = new BlockingSaveStoredSession(binding);
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(access, player, store);
        // A background save posts its observation back to the UI queue in production.
        var dispatcher = new ControlledDispatcher();
        var viewModel = new AudioPlayerViewModel(
            dispatcher, UiStringTestData.Library(), new Provider(session));
        var first = Asset("First", 1257);
        var second = Asset("Second", 1258);
        viewModel.UpdateLibrarySelection(Details(first.Card), [first.Card, second.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        dispatcher.Drain();
        var revision = session.GetState().QueueRevision;
        if (undo)
        {
            await viewModel.RemoveQueueEntryAsync(viewModel.QueueRows[1], token);
            dispatcher.Drain();
            Assert.Equal(revision + 1, session.GetState().QueueRevision);
            Assert.Equal(first.Card.Id, Assert.Single(viewModel.QueueRows).EntryId);
            Assert.True(viewModel.CanUndoQueueEntryRemoval);
        }
        var before = session.GetState();
        store.BlockSaves = true;
        Task flush = session.FlushAsync(token);
        await store.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Task edit;
        try
        {
            edit = undo
                ? viewModel.UndoQueueEntryRemovalCommand.ExecuteAsync(null)
                : viewModel.RemoveQueueEntryAsync(viewModel.QueueRows[0], token);
            Assert.False(edit.IsCompleted);
            Assert.True(viewModel.IsBusy);
            viewModel.SealTransportPresentation();
        }
        finally
        {
            store.ReleaseSave.TrySetResult();
        }
        await Task.WhenAll(flush, edit).WaitAsync(TimeSpan.FromSeconds(5), token);
        dispatcher.Drain();
        await viewModel.DrainTransportPresentationAsync(token).WaitAsync(TimeSpan.FromSeconds(5), token);
        var state = session.GetState();
        Assert.Equal(before.QueueRevision, state.QueueRevision);
        Assert.Equal(before.Queue.Entries, state.Queue.Entries);
        Assert.Equal(AudioPlaybackState.Playing, state.State);
        Assert.Equal(0, player.StopCalls);
        Assert.Equal(1, access.OpenCalls);
        Assert.False(viewModel.CanUndoQueueEntryRemoval);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task Remove_and_undo_report_the_memory_change_and_any_save_error(bool undo, bool conflict)
    {
        var token = TestContext.Current.CancellationToken;
        var binding = Binding();
        var store = new MutableStoredSession(binding);
        var session = new AudioPlaybackSession(new Access(binding), new Player(), store);
        var first = Entry(Guid.NewGuid());
        var second = Entry(Guid.NewGuid());
        await session.SetQueueAsync([first, second], first.EntryId, token);
        var strings = UiStringTestData.Library();
        var viewModel = new AudioPlayerViewModel(new ImmediateDispatcher(), strings, new Provider(session));
        await viewModel.InitializeAsync(token);
        var row = viewModel.QueueRows[1];
        if (undo)
            await viewModel.RemoveQueueEntryAsync(row, token);
        store.ConflictNextSave = conflict;
        store.FailNextSave = !conflict;

        if (undo)
            await viewModel.UndoQueueEntryRemovalCommand.ExecuteAsync(null);
        else
            await viewModel.RemoveQueueEntryAsync(row, token);

        Assert.Equal(!undo, viewModel.CanUndoQueueEntryRemoval);
        Assert.Equal(undo ? 2 : 1, session.GetState().Queue.Entries.Count);
        viewModel.SetTransportStatus("Refresh");
        Assert.Contains(string.Format(System.Globalization.CultureInfo.CurrentCulture,
            strings.Get(undo ? UiTextKey.AudioQueueEntryRemovalUndoneFormat :
                UiTextKey.AudioQueueEntryRemovedFormat), row.Title),
            viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Contains(strings.Get(conflict ? UiTextKey.AudioPersistenceConflict :
            UiTextKey.AudioPersistenceFailed), viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Undo_remove_command_restores_exact_entry_and_preserves_playback()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset first = Asset("First track", 81);
        AudioAsset removed = Asset("Removed track", 82);
        AudioAsset third = Asset("Third track", 83);
        var player = new Player();
        var access = new Access(Binding());
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(first.Card),
            [first.Card, removed.Card, third.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        player.PublishObservation(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(19),
            TimeSpan.FromMinutes(1));
        long beforeRevision =
            session.GetState().QueueRevision;
        int canExecuteNotifications = 0;
        viewModel.UndoQueueEntryRemovalCommand
            .CanExecuteChanged += (_, _) =>
                canExecuteNotifications++;

        await viewModel.RemoveQueueEntryAsync(
            removed.Card.Id,
            token);

        AudioSessionState removedState =
            session.GetState();
        Assert.Equal(
            [first.Card.Id, third.Card.Id],
            removedState.Queue.Entries.Select(
                entry => entry.EntryId));
        Assert.Equal(
            first.Card.Id,
            removedState.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, removedState.State);
        Assert.Equal(
            TimeSpan.FromSeconds(19),
            removedState.Position);
        Assert.True(removedState.QueueRevision > beforeRevision);
        Assert.True(viewModel.CanUndoQueueEntryRemoval);
        Assert.True(
            viewModel.UndoQueueEntryRemovalCommand
                .CanExecute(null));
        Assert.Equal(
            Visibility.Visible,
            viewModel.UndoQueueEntryRemovalVisibility);
        Assert.Contains(
            "Removed track",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.True(canExecuteNotifications > 0);

        await viewModel.UndoQueueEntryRemovalCommand
            .ExecuteAsync(null);

        AudioSessionState restored =
            session.GetState();
        Assert.Equal(
            [first.Card.Id, removed.Card.Id, third.Card.Id],
            restored.Queue.Entries.Select(
                entry => entry.EntryId));
        Assert.Equal(
            first.Card.Id,
            restored.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, restored.State);
        Assert.Equal(
            TimeSpan.FromSeconds(19),
            restored.Position);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(1, player.PrepareCalls);
        Assert.Equal(1, player.PlayCalls);
        Assert.False(viewModel.CanUndoQueueEntryRemoval);
        Assert.False(
            viewModel.UndoQueueEntryRemovalCommand
                .CanExecute(null));
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.UndoQueueEntryRemovalVisibility);
        Assert.Contains(
            "Removed track",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Undo_remove_restores_one_duplicate_asset_entry_and_later_edit_invalidates_it()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset duplicate = Asset("Duplicate asset", 91);
        AudioAsset later = Asset("Later track", 92);
        var reference = new AudioAssetReference(
            duplicate.Card.Id,
            duplicate.Card.MetadataVersion);
        AudioQueueEntry first = new(Guid.NewGuid(), reference);
        AudioQueueEntry second = new(Guid.NewGuid(), reference);
        AudioQueueEntry laterEntry = new(
            later.Card.Id,
            new AudioAssetReference(
                later.Card.Id,
                later.Card.MetadataVersion));
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player(),
            store: null,
            shuffleRandom: new Random(1));
        await session.SetQueueAsync(
            [first, second],
            first.EntryId,
            token);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(token);

        await viewModel.RemoveQueueEntryAsync(
            second.EntryId,
            token);
        Assert.True(viewModel.CanUndoQueueEntryRemoval);
        await viewModel.UndoQueueEntryRemovalCommand
            .ExecuteAsync(null);

        AudioSessionState restored =
            session.GetState();
        Assert.Equal(
            [first.EntryId, second.EntryId],
            restored.Queue.Entries.Select(
                entry => entry.EntryId));
        Assert.Equal(first, restored.Queue.Entries[0]);
        Assert.Equal(second, restored.Queue.Entries[1]);

        await viewModel.RemoveQueueEntryAsync(
            second.EntryId,
            token);
        Assert.True(viewModel.CanUndoQueueEntryRemoval);
        await session.AppendQueueEntriesAsync(
            [laterEntry],
            token);
        await WaitUntilAsync(
            () => !viewModel.CanUndoQueueEntryRemoval,
            token);

        await viewModel.UndoQueueEntryRemovalCommand
            .ExecuteAsync(null);

        Assert.Equal(
            [first.EntryId, laterEntry.EntryId],
            session.GetState().Queue.Entries.Select(
                entry => entry.EntryId));
        Assert.False(viewModel.CanUndoQueueEntryRemoval);
    }

    [Fact]
    public async Task Clear_queue_after_remove_leaves_only_clear_undo()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset first = Asset("First track", 101);
        AudioAsset removed = Asset("Removed track", 102);
        AudioAsset third = Asset("Third track", 103);
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player(),
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(first.Card),
            [first.Card, removed.Card, third.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        await viewModel.RemoveQueueEntryAsync(
            removed.Card.Id,
            token);
        Assert.True(viewModel.CanUndoQueueEntryRemoval);

        await viewModel.ClearQueueCommand.ExecuteAsync(null);

        Assert.True(viewModel.CanUndoClearQueue);
        Assert.False(viewModel.CanUndoQueueEntryRemoval);
        await viewModel.UndoQueueEntryRemovalCommand
            .ExecuteAsync(null);
        Assert.Empty(session.GetState().Queue.Entries);

        await viewModel.UndoClearQueueCommand.ExecuteAsync(null);

        Assert.Equal(
            [first.Card.Id, third.Card.Id],
            session.GetState().Queue.Entries.Select(
                entry => entry.EntryId));
        Assert.False(viewModel.CanUndoClearQueue);
        Assert.False(viewModel.CanUndoQueueEntryRemoval);
    }

    [Fact]
    public async Task Removing_last_current_item_keeps_undo_visible_and_restores_paused()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset only = Asset("Only track", 111);
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(only.Card),
            [only.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        player.PublishObservation(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(4),
            TimeSpan.FromMinutes(1));

        await viewModel.RemoveQueueEntryAsync(
            only.Card.Id,
            token);

        Assert.Empty(session.GetState().Queue.Entries);
        Assert.Equal(Visibility.Visible, viewModel.PlayerVisibility);
        Assert.True(viewModel.CanUndoQueueEntryRemoval);

        await viewModel.UndoQueueEntryRemovalCommand
            .ExecuteAsync(null);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            [only.Card.Id],
            state.Queue.Entries.Select(
                entry => entry.EntryId));
        Assert.Equal(only.Card.Id, state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, state.State);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(1, player.PrepareCalls);
        Assert.Equal(1, player.PlayCalls);
        Assert.False(viewModel.CanUndoQueueEntryRemoval);
    }

    [Fact]
    public async Task Undo_remove_after_deleted_current_starts_next_keeps_next_playing()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset first = Asset("Deleted current", 121);
        AudioAsset next = Asset("Started next", 122);
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        await session.SetQueueAsync(
            [
                new AudioQueueEntry(
                    first.Card.Id,
                    new AudioAssetReference(
                        first.Card.Id,
                        first.Card.MetadataVersion)),
                new AudioQueueEntry(
                    next.Card.Id,
                    new AudioAssetReference(
                        next.Card.Id,
                        next.Card.MetadataVersion))
            ],
            first.Card.Id,
            token);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(token);
        await viewModel.TogglePlayPauseAsync(token);
        player.PublishObservation(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(3),
            TimeSpan.FromMinutes(1));

        await viewModel.RemoveQueueEntryAsync(
            first.Card.Id,
            token);
        Assert.Equal(
            next.Card.Id,
            session.GetState().Queue.CurrentEntryId);
        Assert.Equal(
            AudioPlaybackState.Paused,
            session.GetState().State);

        await viewModel.TogglePlayPauseAsync(token);
        player.PublishObservation(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(7),
            TimeSpan.FromMinutes(1));
        int openCallsBeforeUndo = access.OpenCalls;
        int prepareCallsBeforeUndo = player.PrepareCalls;
        int playCallsBeforeUndo = player.PlayCalls;
        int stopCallsBeforeUndo = player.StopCalls;
        Assert.True(viewModel.CanUndoQueueEntryRemoval);

        await viewModel.UndoQueueEntryRemovalCommand
            .ExecuteAsync(null);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            [first.Card.Id, next.Card.Id],
            state.Queue.Entries.Select(
                entry => entry.EntryId));
        Assert.Equal(next.Card.Id, state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, state.State);
        Assert.Equal(TimeSpan.FromSeconds(7), state.Position);
        Assert.Equal(openCallsBeforeUndo, access.OpenCalls);
        Assert.Equal(prepareCallsBeforeUndo, player.PrepareCalls);
        Assert.Equal(playCallsBeforeUndo, player.PlayCalls);
        Assert.Equal(stopCallsBeforeUndo, player.StopCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pending_clear_cannot_erase_a_newer_queue_or_clear_a_sealed_player(bool seal)
    {
        var token = TestContext.Current.CancellationToken;
        var current = Asset("Current", 1241);
        var appended = Entry(Guid.NewGuid());
        var binding = Binding();
        var access = new Access(binding);
        var player = new Player();
        var store = new BlockingSaveStoredSession(binding);
        var session = new AudioPlaybackSession(access, player, store, shuffleRandom: new Random(1));
        var strings = UiStringTestData.Library();
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(), strings, new Provider(session));
        viewModel.UpdateLibrarySelection(Details(current.Card), [current.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        player.PublishTick(TimeSpan.FromSeconds(14));
        Assert.True(viewModel.CanClearQueue);
        AudioSessionState before = session.GetState();
        store.BlockSaves = true;
        Task flush = session.FlushAsync(token);
        await store.SaveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Task change;
        Task pendingClear;
        try
        {
            change = seal
                ? Task.CompletedTask
                : session.AppendQueueEntriesAsync([appended], token);
            pendingClear = viewModel.ClearQueueCommand.ExecuteAsync(null);
            Assert.False(pendingClear.IsCompleted);
            if (seal)
                viewModel.SealTransportPresentation();
        }
        finally
        {
            store.ReleaseSave.TrySetResult();
        }
        await Task.WhenAll(flush, change, pendingClear).WaitAsync(TimeSpan.FromSeconds(5), token);

        var after = session.GetState();
        Assert.Equal(before.QueueRevision + (seal ? 0 : 1), after.QueueRevision);
        Assert.Equal(current.Card.Id, after.Queue.CurrentEntryId);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(0, player.StopCalls);
        Assert.False(viewModel.CanUndoClearQueue);
        Assert.False(Assert.Single(access.Leases).Disposed);
        if (seal)
        {
            Assert.False(viewModel.CanClearQueue);
            return;
        }

        Assert.Equal(appended, after.Queue.Entries[1]);
        viewModel.SetTransportStatus("Refresh before retry");
        Assert.Contains(strings.Get(UiTextKey.AudioQueueEditSuperseded),
            viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.True(viewModel.CanClearQueue);
        await viewModel.ClearQueueCommand.ExecuteAsync(null);
        Assert.Empty(session.GetState().Queue.Entries);
        Assert.True(viewModel.CanUndoClearQueue);
        await viewModel.UndoClearQueueCommand.ExecuteAsync(null);
        var restored = session.GetState();
        viewModel.SetTransportStatus(null);
        Assert.DoesNotContain(strings.Get(UiTextKey.AudioQueueEditSuperseded),
            viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(after.Queue.Entries, restored.Queue.Entries);
        Assert.Equal(current.Card.Id, restored.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, restored.State);
        Assert.Equal(1, player.StopCalls);
        Assert.Equal(1, player.PlayCalls);
    }

    [Fact]
    public async Task Undo_clear_restores_one_paused_queue_with_blocked_identity()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset first = Asset("First track", 31);
        AudioAsset second = Asset("Second track", 32);
        AudioQueueEntry firstEntry = new(
            first.Card.Id,
            new AudioAssetReference(
                first.Card.Id,
                first.Card.MetadataVersion));
        AudioQueueEntry secondEntry = new(
            second.Card.Id,
            new AudioAssetReference(
                second.Card.Id,
                second.Card.MetadataVersion));
        var access = new Access(Binding());
        var player = new Player();
        var session = new AudioPlaybackSession(
            access,
            player,
            store: null,
            shuffleRandom: new Random(1));
        await session.RestoreAsync(
            new AudioQueueSnapshot(
                session.Binding,
                [firstEntry, secondEntry],
                firstEntry.EntryId,
                new Dictionary<Guid, AudioSavedProgress>(),
                AudioRepeatMode.All,
                Shuffle: false,
                PlaybackOrder:
                    [firstEntry.EntryId, secondEntry.EntryId],
                BlockedEntries: new Dictionary<Guid, string>
                {
                    [secondEntry.EntryId] =
                        AudioErrorCode.RestoreUnmapped
                }),
            token);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(token);
        long beforeRevision = session.GetState().QueueRevision;

        await viewModel.ClearQueueCommand.ExecuteAsync(null);

        AudioSessionState cleared = session.GetState();
        Assert.Empty(cleared.Queue.Entries);
        Assert.True(viewModel.CanUndoClearQueue);
        Assert.Equal(Visibility.Visible, viewModel.PlayerVisibility);
        Assert.Equal(Visibility.Visible, viewModel.UndoClearQueueVisibility);
        Assert.True(cleared.QueueRevision > beforeRevision);

        await viewModel.UndoClearQueueCommand.ExecuteAsync(null);

        AudioSessionState restored = session.GetState();
        Assert.Equal(
            [firstEntry.EntryId, secondEntry.EntryId],
            restored.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(firstEntry.EntryId, restored.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, restored.State);
        Assert.Equal(AudioRepeatMode.All, restored.Queue.RepeatMode);
        Assert.Empty(restored.Queue.Progress);
        Assert.Equal(
            AudioErrorCode.RestoreUnmapped,
            restored.Queue.BlockedEntries?[secondEntry.EntryId]);
        Assert.False(viewModel.CanUndoClearQueue);
        Assert.False(viewModel.UndoClearQueueCommand.CanExecute(null));
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public async Task Undo_clear_is_rejected_after_a_later_queue_edit()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset first = Asset("First track", 41);
        AudioAsset second = Asset("Later track", 42);
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player(),
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(first.Card),
            [first.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        await viewModel.ClearQueueCommand.ExecuteAsync(null);
        Assert.True(viewModel.CanUndoClearQueue);

        AudioQueueEntry later = new(
            second.Card.Id,
            new AudioAssetReference(
                second.Card.Id,
                second.Card.MetadataVersion));
        await session.SetQueueAsync([later], later.EntryId, token);
        await WaitUntilAsync(
            () => !viewModel.CanUndoClearQueue,
            token);

        await viewModel.UndoClearQueueCommand.ExecuteAsync(null);

        Assert.Equal(
            [later.EntryId],
            session.GetState().Queue.Entries
                .Select(entry => entry.EntryId));
        Assert.False(viewModel.CanUndoClearQueue);
    }

    [Fact]
    public async Task Undo_clear_queued_behind_a_later_queue_write_cannot_replace_it()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset first = Asset("Cleared track", 43);
        AudioAsset later = Asset("Later track", 44);
        AudioQueueEntry firstEntry = new(
            first.Card.Id,
            new AudioAssetReference(
                first.Card.Id,
                first.Card.MetadataVersion));
        var loaderStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLoader = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player(),
            store: null,
            shuffleRandom: new Random(1));
        await session.RestoreAsync(
            new AudioQueueSnapshot(
                session.Binding,
                [firstEntry],
                firstEntry.EntryId,
                new Dictionary<Guid, AudioSavedProgress>(),
                AudioRepeatMode.Off,
                Shuffle: false,
                PlaybackOrder: [firstEntry.EntryId]),
            token);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(token);
        await viewModel.ClearQueueCommand.ExecuteAsync(null);
        Assert.True(viewModel.CanUndoClearQueue);

        viewModel.UpdateLibrarySelection(
            Details(later.Card),
            [later.Card],
            async cancellationToken =>
            {
                loaderStarted.TrySetResult();
                await releaseLoader.Task.WaitAsync(cancellationToken);
                return [later.Card];
            });
        Task laterQueueWrite =
            viewModel.PlaySelectedCommand.ExecuteAsync(null);
        await loaderStarted.Task.WaitAsync(token);
        Assert.Empty(session.GetState().Queue.Entries);
        Task staleUndo =
            viewModel.UndoClearQueueCommand.ExecuteAsync(null);
        Assert.False(staleUndo.IsCompleted);

        releaseLoader.SetResult();
        await laterQueueWrite.WaitAsync(token);
        await staleUndo.WaitAsync(token);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            [later.Card.Id],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(later.Card.Id, state.Queue.CurrentEntryId);
        Assert.False(viewModel.CanUndoClearQueue);
    }

    [Fact]
    public async Task Queue_heading_does_not_rebuild_or_notify_on_playback_tick()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset cardA = Asset("First track", 21);
        AudioAsset cardB = Asset("Second track", 22);
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(cardA.Card),
            [cardA.Card, cardB.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => viewModel.QueueHeading == "播放队列 · 第 1/2 首",
            token);

        int headingNotifications = 0;
        int queueCollectionChanges = 0;
        var positionPublished = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AudioPlayerViewModel.QueueHeading))
            {
                headingNotifications++;
            }
            else if (args.PropertyName
                    == nameof(AudioPlayerViewModel.PositionSeconds)
                && viewModel.PositionSeconds == 5)
            {
                positionPublished.TrySetResult();
            }
        };
        viewModel.QueueRows.CollectionChanged += (_, _) =>
            queueCollectionChanges++;

        player.PublishTick(TimeSpan.FromSeconds(5));
        await positionPublished.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);

        Assert.Equal(0, headingNotifications);
        Assert.Equal(0, queueCollectionChanges);
        Assert.Equal("播放队列 · 第 1/2 首", viewModel.QueueHeading);
    }

    [Fact]
    public async Task Relative_seek_controls_follow_ticks_pause_and_end_boundaries()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset card = Asset("Relative seek track", 31);
        var player = new Player
        {
            SeekState = AudioPlaybackState.Playing
        };
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(card.Card),
            [card.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);

        Assert.False(viewModel.CanSeekBackward);
        Assert.True(viewModel.CanSeekForward);
        Assert.Contains("开头", viewModel.SeekBackwardHelpText);

        player.PublishTick(TimeSpan.FromSeconds(10));
        await WaitUntilAsync(
            () => viewModel.PositionSeconds == 10
                && viewModel.CanSeekBackward,
            token);
        Assert.True(viewModel.CanSeekForward);

        player.PublishTick(TimeSpan.FromSeconds(50));
        await WaitUntilAsync(
            () => viewModel.PositionSeconds == 50
                && !viewModel.CanSeekForward,
            token);
        Assert.True(viewModel.CanSeekBackward);
        Assert.Contains("剩余不超过 10 秒", viewModel.SeekForwardHelpText);

        await viewModel.SeekBackward10Async(token);
        Assert.Equal(TimeSpan.FromSeconds(40), player.LastSeekPosition);
        Assert.Equal(1, player.SeekCalls);
        Assert.Equal(1, player.PlayCalls);
        Assert.Equal(0, player.StopCalls);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);

        player.PublishObservation(
            AudioPlaybackState.Paused,
            TimeSpan.Zero,
            TimeSpan.FromMinutes(1));
        await WaitUntilAsync(
            () => viewModel.CanSeekForward
                && !viewModel.CanSeekBackward,
            token);

        player.PublishObservation(
            AudioPlaybackState.Playing,
            position: null,
            TimeSpan.FromMinutes(1));
        await WaitUntilAsync(
            () => !viewModel.CanSeekBackward
                && !viewModel.CanSeekForward,
            token);
        Assert.Contains("实际播放位置", viewModel.SeekForwardHelpText);
        Assert.Equal(0, player.StopCalls);
    }

    [Fact]
    public async Task Position_scrub_suppresses_relative_seek_and_end_releases_it()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset card = Asset("Scrub track", 32);
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(card.Card),
            [card.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        Assert.True(viewModel.CanSeekForward);

        viewModel.BeginPositionScrub();
        Assert.False(viewModel.CanSeekBackward);
        Assert.False(viewModel.CanSeekForward);
        Assert.Contains("正在调整进度", viewModel.SeekForwardHelpText);
        await viewModel.SeekForward10Async(token);
        Assert.Equal(0, player.SeekCalls);

        viewModel.EndPositionScrub();
        Assert.True(viewModel.CanSeekForward);
        Assert.Equal(0, player.StopCalls);
    }

    [Fact]
    public async Task Click_rejects_a_stale_displayed_ticket_after_same_entry_replay()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset cardA = Asset("Same visual A", 41);
        AudioAsset cardB = Asset("Other visual B", 42);
        var dispatcher = new ControlledDispatcher();
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            dispatcher,
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(
            Details(cardA.Card),
            [cardA.Card, cardB.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        dispatcher.Drain();
        Assert.True(viewModel.CanSeekForward);
        Assert.Equal(cardA.Card.Id, viewModel.CurrentEntryId);
        AudioTransportTicket oldTicket =
            Assert.IsType<AudioTransportTicket>(
                session.TryCreateTransportTicket());
        Guid entryA = session.GetState().Queue.Entries.Single(
            entry => entry.Asset.AssetId == cardA.Card.Id).EntryId;
        Guid entryB = session.GetState().Queue.Entries.Single(
            entry => entry.Asset.AssetId == cardB.Card.Id).EntryId;

        await session.SelectAsync(entryB, false, token);
        await session.SelectAsync(entryA, true, token);
        Assert.Equal(cardA.Card.Id, viewModel.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, session.GetState().State);
        AudioTransportTicket newTicket =
            Assert.IsType<AudioTransportTicket>(
                session.TryCreateTransportTicket());
        Assert.NotEqual(
            oldTicket.RequestedPlaybackId,
            newTicket.RequestedPlaybackId);
        int seeksBeforeClick = player.SeekCalls;
        int stopsBeforeClick = player.StopCalls;

        await viewModel.SeekForward10Async(token);

        Assert.Equal(seeksBeforeClick, player.SeekCalls);
        Assert.Equal(stopsBeforeClick, player.StopCalls);
        Assert.Equal(cardA.Card.Id, session.GetState().Queue.CurrentEntryId);
        dispatcher.Drain();

        Assert.True(viewModel.CanSeekForward);
        Assert.Equal(cardA.Card.Id, viewModel.CurrentEntryId);
        int seeksBeforeCurrentClick = player.SeekCalls;
        await viewModel.SeekForward10Async(token);
        Assert.Equal(seeksBeforeCurrentClick + 1, player.SeekCalls);
        Assert.Equal(TimeSpan.FromSeconds(10), player.LastSeekPosition);
    }

    [Fact]
    public async Task Missing_provider_keeps_audio_ui_truthful_and_disabled()
    {
        AudioAsset card = Asset("Unavailable track", 3);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library());

        viewModel.UpdateLibrarySelection(
            Details(card.Card),
            [card.Card]);

        Assert.True(viewModel.HasSelectedTrack);
        Assert.False(viewModel.CanPlaySelected);
        Assert.Equal(
            "此版本暂不提供音频播放。",
            viewModel.StatusMessage);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        Assert.False(viewModel.HasCurrentTrack);
    }

    [Fact]
    public async Task Unsupported_playback_stays_visible_and_disables_transport()
    {
        AudioAsset card = Asset("Unsupported track", 4);
        var player = new Player
        {
            PlayState = AudioPlaybackState.Unsupported
        };
        var session = new AudioPlaybackSession(
            new Access(Binding()), player, store: null, shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(Details(card.Card), [card.Card]);

        await viewModel.PlaySelectedCommand.ExecuteAsync(null);

        Assert.Equal(AudioPlaybackState.Unsupported, session.GetState().State);
        Assert.Equal("不支持此音频格式。", viewModel.StatusMessage);
        Assert.False(viewModel.CanControlCurrent);
    }

    [Fact]
    public async Task Busy_transition_notifies_dependent_bindings_at_both_boundaries()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset cardA = Asset("First track", 1);
        AudioAsset cardB = Asset("Middle track", 2);
        AudioAsset cardC = Asset("Last track", 3);
        var cards = new[] { cardA.Card, cardB.Card, cardC.Card };
        var playGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var player = new Player { PlayGate = playGate };
        var session = new AudioPlaybackSession(
            new Access(Binding()), player, store: null, shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(Details(cardB.Card), cards);

        string[] dependentProperties =
        [
            nameof(AudioPlayerViewModel.CanPlaySelected),
            nameof(AudioPlayerViewModel.CanPrevious),
            nameof(AudioPlayerViewModel.CanNext),
            nameof(AudioPlayerViewModel.CanSeek),
        ];
        var notifications = dependentProperties.ToDictionary(
            property => property,
            _ => new List<bool>(),
            StringComparer.Ordinal);
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not { } property
                || !notifications.TryGetValue(property, out List<bool>? values))
                return;
            values.Add(property switch
            {
                nameof(AudioPlayerViewModel.CanPlaySelected) =>
                    viewModel.CanPlaySelected,
                nameof(AudioPlayerViewModel.CanPrevious) =>
                    viewModel.CanPrevious,
                nameof(AudioPlayerViewModel.CanNext) =>
                    viewModel.CanNext,
                nameof(AudioPlayerViewModel.CanSeek) =>
                    viewModel.CanSeek,
                _ => throw new InvalidOperationException(property)
            });
        };

        Task execution = viewModel.PlaySelectedCommand.ExecuteAsync(null);
        await player.PlayStarted.Task.WaitAsync(token);

        Assert.True(viewModel.IsBusy);
        AssertDependentNotifications(notifications, expected: false);

        playGate.SetResult();
        await execution.WaitAsync(token);

        Assert.False(viewModel.IsBusy);
        Assert.Equal(cardB.Card.Id, session.GetState().Queue.CurrentEntryId);
        AssertDependentNotifications(notifications, expected: true);
        Assert.True(viewModel.CanControlCurrent);
    }

    [Theory]
    [InlineData(AudioPlaybackSession.MaximumQueueEntries, 511)]
    [InlineData(AudioPlaybackSession.MaximumQueueEntries + 1, 512)]
    [InlineData(AudioPlaybackSession.MaximumQueueEntries + 1, 256)]
    [InlineData(520, 515)]
    public async Task Large_audio_library_queue_keeps_the_selected_track_within_capacity(
        int trackCount,
        int selectedIndex)
    {
        LibraryAssetDto[] cards = Enumerable.Range(1, trackCount)
            .Select(index => Asset($"Track {index}", index).Card)
            .ToArray();
        LibraryAssetDto selected = cards[selectedIndex];
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(Binding()), player, store: null, shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));

        viewModel.UpdateLibrarySelection(Details(selected), cards);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);

        AudioSessionState state = session.GetState();
        int expectedCount = Math.Min(
            trackCount,
            AudioPlaybackSession.MaximumQueueEntries);
        Assert.Equal(expectedCount, state.Queue.Entries.Count);
        Assert.Equal(selected.Id, state.Queue.CurrentEntryId);
        Assert.Contains(
            state.Queue.Entries,
            entry => entry.EntryId == selected.Id);
        int suffixCount = Math.Min(
            AudioPlaybackSession.MaximumQueueEntries,
            trackCount - selectedIndex);
        int prefixCount =
            AudioPlaybackSession.MaximumQueueEntries - suffixCount;
        int start = selectedIndex - prefixCount;
        Assert.Equal(
            cards
                .Skip(start)
                .Take(AudioPlaybackSession.MaximumQueueEntries)
                .Select(card => card.Id),
            state.Queue.Entries.Select(entry => entry.EntryId));

        if (trackCount > AudioPlaybackSession.MaximumQueueEntries)
        {
            if (start > 0)
            {
                Assert.DoesNotContain(
                    state.Queue.Entries,
                    entry => entry.EntryId == cards[start - 1].Id);
            }
            Assert.Contains(
                AudioPlaybackSession.MaximumQueueEntries.ToString(
                    System.Globalization.CultureInfo.InvariantCulture),
                viewModel.StatusMessage);
            Assert.Contains(
                trackCount.ToString(
                    System.Globalization.CultureInfo.InvariantCulture),
                viewModel.StatusMessage);
            Assert.Contains("容量", viewModel.StatusMessage);
        }
        else
        {
            Assert.Equal(string.Empty, viewModel.StatusMessage);
        }
    }

    [Fact]
    public async Task Restored_unmapped_entry_is_blocked_but_can_be_removed()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset card = Asset("Unmapped restored track", 3);
        AudioSpaceBinding binding = Binding();
        var entry = new AudioQueueEntry(
            card.Card.Id,
            new AudioAssetReference(card.Card.Id, card.Card.MetadataVersion));
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entry],
            entry.EntryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entry.EntryId],
            new Dictionary<Guid, string>
            {
                [entry.EntryId] = AudioErrorCode.RestoreUnmapped
            });
        var store = new StoredSession(binding, new(1, snapshot));
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(access, player, store);
        await session.RestoreSavedAsync(token);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        viewModel.UpdateLibrarySelection(Details(card.Card), [card.Card]);

        await viewModel.TogglePlayPauseAsync(token);

        string blockedText =
            "此队列项来自未映射的恢复内容，当前空间不能播放；请移除该项后继续。";
        Assert.Equal(AudioPlaybackState.Blocked, session.GetState().State);
        Assert.Equal(AudioErrorCode.RestoreUnmapped, session.GetState().ErrorCode);
        Assert.Equal(blockedText, viewModel.StateText);
        Assert.Equal(blockedText, viewModel.StatusMessage);
        Assert.False(viewModel.CanControlCurrent);
        Assert.False(viewModel.CanPrevious);
        Assert.False(viewModel.CanNext);
        Assert.False(viewModel.CanSeek);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PlayCalls);

        await viewModel.RemoveQueueEntryAsync(entry.EntryId, token);

        Assert.Empty(session.GetState().Queue.Entries);
        Assert.False(viewModel.HasCurrentTrack);
        Assert.True(viewModel.CanUndoQueueEntryRemoval);
        Assert.Contains(
            "Unmapped restored track",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Startup_initialization_restores_the_saved_queue_paused_once()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset card = Asset("Restored track", 5);
        AudioSpaceBinding binding = Binding();
        var entry = new AudioQueueEntry(
            card.Card.Id,
            new AudioAssetReference(card.Card.Id, card.Card.MetadataVersion));
        var savedProgress = new AudioSavedProgress(
            new AudioSourceVersion(
                card.Card.Id,
                card.Card.MetadataVersion,
                new string('A', 64),
                8),
            TimeSpan.FromSeconds(12),
            TimeSpan.FromSeconds(45),
            Completed: false);
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entry],
            entry.EntryId,
            new Dictionary<Guid, AudioSavedProgress>
            {
                [entry.EntryId] = savedProgress
            },
            AudioRepeatMode.Off,
            false,
            [entry.EntryId]);
        var store = new StoredSession(binding, new(1, snapshot));
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(access, player, store);
        var provider = new Provider(session);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            provider);

        await viewModel.InitializeAsync(token);

        AudioSessionState state = session.GetState();
        Assert.Equal(AudioPlaybackState.Paused, state.State);
        Assert.Equal(card.Card.Id, state.Queue.CurrentEntryId);
        Assert.Equal(savedProgress, state.Queue.Progress[entry.EntryId]);
        Assert.Null(state.Position);
        Assert.Null(state.Duration);
        Assert.True(viewModel.HasCurrentTrack);
        Assert.True(viewModel.CanControlCurrent);
        Assert.Equal(Visibility.Visible, viewModel.PlayerVisibility);
        Assert.Equal("已暂停", viewModel.StateText);
        Assert.Equal("--:--", viewModel.PositionText);
        Assert.Equal("--:--", viewModel.DurationText);
        Assert.Equal(string.Empty, viewModel.StatusMessage);
        Assert.Single(viewModel.QueueRows);
        Assert.True(viewModel.QueueRows[0].IsCurrent);
        Assert.Equal("播放队列 · 第 1/1 首", viewModel.QueueHeading);
        Assert.Equal(1, provider.GetCalls);
        Assert.Equal(1, store.LoadCalls);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);

        await viewModel.InitializeAsync(token);

        Assert.Equal(1, provider.GetCalls);
        Assert.Equal(1, store.LoadCalls);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public async Task Restored_queue_labels_resolve_by_asset_id_when_visible_page_is_empty()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset alphaTwo = Asset("Alpha 2", 12);
        AudioAsset betaOne = Asset("Beta 1", 21);
        AudioAsset alphaTen = Asset("Alpha 10", 110);
        Guid alphaTwoEntry = Guid.NewGuid();
        Guid betaOneEntry = Guid.NewGuid();
        Guid alphaTenEntry = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry[] entries =
        [
            new(
                alphaTwoEntry,
                new AudioAssetReference(
                    alphaTwo.Card.Id,
                    alphaTwo.Card.MetadataVersion)),
            new(
                betaOneEntry,
                new AudioAssetReference(
                    betaOne.Card.Id,
                    betaOne.Card.MetadataVersion)),
            new(
                alphaTenEntry,
                new AudioAssetReference(
                    alphaTen.Card.Id,
                    alphaTen.Card.MetadataVersion)),
        ];
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            entries,
            alphaTwoEntry,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [alphaTwoEntry, betaOneEntry, alphaTenEntry]);
        var store = new StoredSession(binding, new(1, snapshot));
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(access, player, store);
        var query = new QueueMetadataQuery(
        [
            Metadata(alphaTwo.Card),
            Metadata(betaOne.Card),
            Metadata(alphaTen.Card),
        ]);
        string unknownTrack = UiStringTestData.Library().Get(
            UiTextKey.AudioUnknownTrack);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        viewModel.UpdateLibraryBrowseWindow([], null);

        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount == 1
                && viewModel.QueueRows.Count == 3
                && viewModel.QueueRows.All(row =>
                    row.Title != unknownTrack),
            token);

        Assert.NotEqual(alphaTwoEntry, alphaTwo.Card.Id);
        Assert.NotEqual(betaOneEntry, betaOne.Card.Id);
        Assert.NotEqual(alphaTenEntry, alphaTen.Card.Id);
        Assert.Equal(
            [alphaTwoEntry, betaOneEntry, alphaTenEntry],
            viewModel.QueueRows.Select(row => row.EntryId));
        Assert.Equal(
            ["Alpha 2", "Beta 1", "Alpha 10"],
            viewModel.QueueRows.Select(row => row.Title));
        Assert.Equal("Alpha 2", viewModel.CurrentTitle);
        Assert.Equal("播放队列 · 第 1/3 首", viewModel.QueueHeading);
        Assert.Equal(
            new[] { alphaTwo.Card.Id, betaOne.Card.Id, alphaTen.Card.Id }
                .OrderBy(id => id),
            Assert.Single(query.Requests).OrderBy(id => id));
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);

        viewModel.UpdateLibraryBrowseWindow([], null);
        await viewModel.InitializeAsync(token);

        Assert.Equal(1, query.CallCount);
        Assert.Equal(
            ["Alpha 2", "Beta 1", "Alpha 10"],
            viewModel.QueueRows.Select(row => row.Title));
    }

    [Fact]
    public async Task Queue_locate_searches_resolved_metadata_without_changing_playback()
    {
        AudioAsset alphaOne = Asset("Duplicate title", 61);
        AudioAsset beta = Asset("Other title", 62);
        AudioAsset alphaTwo = Asset("Duplicate title", 63);
        Guid alphaOneEntry = Guid.NewGuid();
        Guid betaEntry = Guid.NewGuid();
        Guid alphaTwoEntry = Guid.NewGuid();
        AudioQueueEntry[] entries =
        [
            new(
                alphaOneEntry,
                new AudioAssetReference(
                    alphaOne.Card.Id,
                    alphaOne.Card.MetadataVersion)),
            new(
                betaEntry,
                new AudioAssetReference(
                    beta.Card.Id,
                    beta.Card.MetadataVersion)),
            new(
                alphaTwoEntry,
                new AudioAssetReference(
                    alphaTwo.Card.Id,
                    alphaTwo.Card.MetadataVersion))
        ];
        var player = new Player
        {
            PlayState = AudioPlaybackState.Paused
        };
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player);
        await session.SetQueueAsync(
            entries,
            alphaOneEntry,
            TestContext.Current.CancellationToken);
        await session.PlayAsync(TestContext.Current.CancellationToken);
        var query = new QueueMetadataQuery(
        [
            Metadata(alphaOne.Card, "Alpha Artist"),
            Metadata(beta.Card, "Beta Artist"),
            Metadata(alphaTwo.Card, "Alpha Artist")
        ]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        await viewModel.InitializeAsync(
            TestContext.Current.CancellationToken);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 3
                && viewModel.QueueRows.All(row =>
                    row.Title != UiStringTestData.Library().Get(
                        UiTextKey.AudioUnknownTrack)),
            TestContext.Current.CancellationToken);
        viewModel.UpdateLibraryBrowseWindow([], null);
        AudioSessionState before = session.GetState();
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        int metadataCalls = query.CallCount;

        viewModel.QueueLocateQuery = "alpha artist";
        viewModel.SearchQueueLocateCommand.Execute(null);

        Assert.Equal(
            [alphaOneEntry, alphaTwoEntry],
            viewModel.QueueLocateResults.Select(result => result.EntryId));
        Assert.Equal(
            ["队列第 1/3 项", "队列第 3/3 项"],
            viewModel.QueueLocateResults.Select(result => result.PositionText));
        Assert.Equal(
            [
                $"条目 ID：{alphaOneEntry:D}",
                $"条目 ID：{alphaTwoEntry:D}"
            ],
            viewModel.QueueLocateResults.Select(result => result.EntryIdText));
        Assert.Equal(metadataCalls, query.CallCount);
        AudioQueueLocateResult first = viewModel.QueueLocateResults[0];
        Assert.True(viewModel.TryResolveQueueLocateTarget(
            first,
            out AudioQueueRow located));
        Assert.Equal(alphaOneEntry, located.EntryId);

        Assert.True(
            viewModel.ReportQueueLocateResultFocusing(first));
        Assert.Contains(
            "播放状态不变",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);
        viewModel.ReportQueueLocateResultFocusFailed(first);
        Assert.Contains(
            "无法聚焦",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);
        viewModel.ReportQueueLocateResultLocated(first);

        AudioSessionState after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(before.Queue.CurrentEntryId, after.Queue.CurrentEntryId);
        Assert.Equal(before.State, after.State);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Contains(
            "播放状态未改变",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);

        viewModel.QueueLocateQuery = string.Empty;
        Assert.Empty(viewModel.QueueLocateResults);
        Assert.False(viewModel.HasQueueLocateResults);

        viewModel.QueueLocateQuery = "alpha";
        viewModel.SearchQueueLocateCommand.Execute(null);
        await session.SetQueueAsync(
            [entries[1]],
            betaEntry,
            TestContext.Current.CancellationToken);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 1,
            TestContext.Current.CancellationToken);
        Assert.Empty(viewModel.QueueLocateResults);
        Assert.False(viewModel.HasQueueLocateResults);
    }

    [Fact]
    public async Task Queue_locate_enriches_same_version_visible_row_when_page_omits_metadata()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset target = Asset("定位填充曲 33", 317);
        Guid entryId = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entry],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entryId]);
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(binding),
            player,
            new StoredSession(binding, new(1, snapshot)));
        var query = new QueueMetadataQuery(
        [
            Metadata(
                target.Card,
                "TraceFold QA",
                songTitle: "Lantern Song")
        ]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        viewModel.UpdateLibraryBrowseWindow([target.Card], null);

        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount == 1
                && viewModel.QueueRows.Count == 1
                && viewModel.QueueRows[0].QueueMetadataResolved
                && viewModel.QueueRows[0].Subtitle.Contains(
                    "TraceFold QA",
                    StringComparison.Ordinal),
            token);

        viewModel.QueueLocateQuery = "Lantern Song";
        viewModel.SearchQueueLocateCommand.Execute(null);

        AudioQueueLocateResult result =
            Assert.Single(viewModel.QueueLocateResults);
        Assert.Equal(entryId, result.EntryId);
        Assert.Equal("定位填充曲 33", result.Title);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public async Task Queue_metadata_cache_keeps_rich_same_version_values_when_visible_page_is_sparse()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset target = Asset("定位填充曲 33", 318);
        Guid entryId = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entry],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entryId]);
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            new StoredSession(binding, new(1, snapshot)));
        var query = new QueueMetadataQuery(
        [
            Metadata(
                target.Card,
                "TraceFold QA",
                songTitle: "Lantern Song")
        ]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        viewModel.UpdateLibraryBrowseWindow([], null);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount == 1
                && viewModel.QueueRows.Single().Subtitle.Contains(
                    "TraceFold QA",
                    StringComparison.Ordinal),
            token);

        viewModel.UpdateLibraryBrowseWindow([target.Card], null);
        await viewModel.DrainTransportPresentationAsync(token);

        Assert.Equal(1, query.CallCount);
        Assert.True(viewModel.QueueRows.Single().QueueMetadataResolved);
        Assert.Contains(
            "TraceFold QA",
            viewModel.QueueRows.Single().Subtitle,
            StringComparison.Ordinal);
        viewModel.QueueLocateQuery = "Lantern Song";
        viewModel.SearchQueueLocateCommand.Execute(null);
        Assert.Single(viewModel.QueueLocateResults);
    }

    [Fact]
    public async Task Queue_locate_marks_same_version_sparse_visible_metadata_as_loading_not_empty()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset target = Asset("定位填充曲 33", 319);
        Guid entryId = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entry],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entryId]);
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            new StoredSession(binding, new(1, snapshot)));
        var metadataReady =
            new TaskCompletionSource<
                IReadOnlyList<LibraryAudioQueueMetadataDto>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var query = new QueueMetadataQuery(
            [],
            (_, cancellationToken) =>
                metadataReady.Task.WaitAsync(cancellationToken));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        viewModel.UpdateLibraryBrowseWindow([target.Card], null);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount == 1
                && !viewModel.QueueRows.Single().QueueMetadataResolved,
            token);

        viewModel.QueueLocateQuery = "TraceFold QA";
        viewModel.SearchQueueLocateCommand.Execute(null);

        Assert.Empty(viewModel.QueueLocateResults);
        Assert.Contains(
            "正在载入",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);

        metadataReady.SetResult(
        [
            Metadata(target.Card, "TraceFold QA")
        ]);
        await WaitUntilAsync(
            () => viewModel.QueueLocateResults.Count == 1,
            token);

        Assert.Equal(entryId, viewModel.QueueLocateResults[0].EntryId);
        Assert.Contains(
            "找到 1",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Queue_locate_waits_for_cold_restored_metadata_and_rechecks_the_submitted_query()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset target = Asset("定位填充曲 33", 313);
        AudioAsset other = Asset("Other track", 314);
        Guid targetEntry = Guid.NewGuid();
        Guid otherEntry = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry[] entries =
        [
            new(
                targetEntry,
                new AudioAssetReference(
                    target.Card.Id,
                    target.Card.MetadataVersion)),
            new(
                otherEntry,
                new AudioAssetReference(
                    other.Card.Id,
                    other.Card.MetadataVersion))
        ];
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            entries,
            targetEntry,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [targetEntry, otherEntry]);
        var store = new StoredSession(binding, new(1, snapshot));
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(access, player, store);
        var metadataReady =
            new TaskCompletionSource<
                IReadOnlyList<LibraryAudioQueueMetadataDto>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var query = new QueueMetadataQuery(
            [],
            (_, cancellationToken) =>
                metadataReady.Task.WaitAsync(cancellationToken));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        viewModel.UpdateLibraryBrowseWindow([], null);

        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount == 1
                && viewModel.QueueRows.Count == 2
                && viewModel.QueueRows.All(row =>
                    row.Title ==
                    UiStringTestData.Library().Get(
                        UiTextKey.AudioUnknownTrack)),
            token);

        viewModel.QueueLocateQuery = "TraceFold QA";
        viewModel.SearchQueueLocateCommand.Execute(null);

        Assert.Empty(viewModel.QueueLocateResults);
        Assert.Contains(
            "正在载入",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);

        metadataReady.SetResult(
        [
            Metadata(target.Card, "TraceFold QA"),
            Metadata(other.Card, "Other Artist")
        ]);
        await WaitUntilAsync(
            () => viewModel.QueueLocateResults.Count == 1
                && viewModel.QueueRows[0].Subtitle.Contains(
                    "TraceFold QA",
                    StringComparison.Ordinal),
            token);

        AudioQueueLocateResult result =
            Assert.Single(viewModel.QueueLocateResults);
        Assert.Equal(targetEntry, result.EntryId);
        Assert.Equal("定位填充曲 33", result.Title);
        Assert.Equal("TraceFold QA", viewModel.QueueLocateQuery);
        Assert.Contains(
            "找到 1",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    [Trait("Effects", "OwnedNativeFilesystemSqlite")]
    public async Task Queue_locate_cold_restored_real_sqlite_projection_finds_tracefold_qa_after_metadata_arrives()
    {
        var token = TestContext.Current.CancellationToken;
        DirectoryInfo fixture = Directory.CreateTempSubdirectory(
            "tracefold-p3b-cold-queue-locate-");
        try
        {
            string databasePath = Path.Combine(
                fixture.FullName,
                "media-desktop.db");
            var factory = new SqliteContextFactory(databasePath);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                await context.Database.MigrateAsync(token);
            }

            const int trackCount = 44;
            Guid[] assetIds = Enumerable.Range(0, trackCount)
                .Select(index => Guid.Parse(
                    "90000000-0000-4000-8000-"
                    + (index + 1).ToString(
                        "D12",
                        System.Globalization.CultureInfo.InvariantCulture)))
                .ToArray();
            HashSet<int> matchingPositions =
                Enumerable.Range(1, 20)
                    .Concat(Enumerable.Range(28, 16))
                    .Select(position => position - 1)
                    .ToHashSet();
            DateTimeOffset now =
                new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
                ForeignKeys = true
            };
            await using (var connection = new SqliteConnection(
                connectionString.ToString()))
            {
                await connection.OpenAsync(token);
                await using SqliteTransaction transaction =
                    connection.BeginTransaction();
                await using SqliteCommand insert =
                    connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO media_assets (
                        id,
                        actual_filename,
                        created_at_utc,
                        display_name,
                        media_kind,
                        metadata_version,
                        normalized_relative_path,
                        relative_path,
                        sha256,
                        size,
                        updated_at_utc)
                    VALUES (
                        $id,
                        $filename,
                        $created,
                        $display,
                        'audio',
                        $version,
                        $normalized,
                        $relative,
                        $sha,
                        64,
                        $updated);

                    INSERT INTO audio_metadata (
                        media_asset_id,
                        album,
                        album_origin,
                        album_artist,
                        album_artist_origin,
                        artist,
                        artist_origin,
                        track,
                        track_origin,
                        disc,
                        disc_origin,
                        year,
                        year_origin,
                        duration_ticks,
                        codec_name,
                        sample_rate,
                        channels,
                        updated_at_utc)
                    VALUES (
                        $id,
                        'Queue Album',
                        'ffprobestreamtags',
                        'Queue Album Artist',
                        'ffprobestreamtags',
                        $artist,
                        'ffprobestreamtags',
                        NULL,
                        'unknown',
                        NULL,
                        'unknown',
                        NULL,
                        'unknown',
                        80000000,
                        'pcm_s16le',
                        16000,
                        1,
                        $updated);
                    """;
                foreach (string name in new[]
                {
                    "$id",
                    "$filename",
                    "$created",
                    "$display",
                    "$version",
                    "$normalized",
                    "$relative",
                    "$sha",
                    "$updated",
                    "$artist"
                })
                {
                    insert.Parameters.Add(
                        new SqliteParameter(name, DBNull.Value));
                }
                for (int index = 0; index < trackCount; index++)
                {
                    string filename =
                        $"Cold-{index + 1:D2}.wav";
                    insert.Parameters["$id"].Value = assetIds[index];
                    insert.Parameters["$filename"].Value = filename;
                    insert.Parameters["$created"].Value = now.AddSeconds(index);
                    insert.Parameters["$display"].Value =
                        $"定位填充曲 {index + 1}";
                    insert.Parameters["$version"].Value = index + 1L;
                    insert.Parameters["$normalized"].Value =
                        filename.ToUpperInvariant();
                    insert.Parameters["$relative"].Value = filename;
                    insert.Parameters["$sha"].Value =
                        (index + 1).ToString(
                            "X64",
                            System.Globalization.CultureInfo.InvariantCulture);
                    insert.Parameters["$updated"].Value =
                        now.AddSeconds(index);
                    insert.Parameters["$artist"].Value =
                        matchingPositions.Contains(index)
                            ? "TraceFold QA"
                            : "Other Artist";
                    await insert.ExecuteNonQueryAsync(token);
                }
                await transaction.CommitAsync(token);
            }

            Guid[] entryIds = Enumerable.Range(0, trackCount)
                .Select(index => Guid.Parse(
                    "91000000-0000-4000-8000-"
                    + (index + 1).ToString(
                        "D12",
                        System.Globalization.CultureInfo.InvariantCulture)))
                .ToArray();
            AudioQueueEntry[] entries = assetIds
                .Select((assetId, index) => new AudioQueueEntry(
                    entryIds[index],
                    new AudioAssetReference(assetId, index + 1L)))
                .ToArray();
            AudioSpaceBinding binding = Binding();
            AudioPersistentSnapshot snapshot = new(
                2,
                AudioPersistentSpaceKey.FromBinding(binding),
                entries,
                entryIds[1],
                new Dictionary<Guid, AudioSavedProgress>(),
                AudioRepeatMode.Off,
                false,
                entryIds);
            var session = new AudioPlaybackSession(
                new Access(binding),
                new Player(),
                new StoredSession(binding, new(1, snapshot)));
            var blocking = new BlockingLibraryQuery(
                new EfLibraryQueryStore(factory));
            var viewModel = new AudioPlayerViewModel(
                new ImmediateDispatcher(),
                UiStringTestData.Library(),
                new Provider(session),
                blocking);
            viewModel.UpdateLibraryBrowseWindow([], null);

            await viewModel.InitializeAsync(token);
            await blocking.Started.Task.WaitAsync(token);
            Assert.Equal(44, viewModel.QueueRows.Count);

            viewModel.QueueLocateQuery = "TraceFold QA";
            viewModel.SearchQueueLocateCommand.Execute(null);

            Assert.Empty(viewModel.QueueLocateResults);
            Assert.Contains(
                "正在载入",
                viewModel.QueueLocateStatusMessage,
                StringComparison.Ordinal);

            blocking.Release.TrySetResult();
            await WaitUntilAsync(
                () => viewModel.QueueLocateResults.Count == 20
                    && viewModel.QueueLocateStatusMessage.Contains(
                        "20/36",
                        StringComparison.Ordinal),
                token);

            viewModel.ShowMoreQueueLocateCommand.Execute(null);

            Assert.Equal(36, viewModel.QueueLocateResults.Count);
            AudioQueueLocateResult target =
                viewModel.QueueLocateResults[20];
            Assert.Equal(entryIds[27], target.EntryId);
            Assert.Equal("定位填充曲 28", target.Title);
            Assert.Equal("队列第 28/44 项", target.PositionText);
        }
        finally
        {
            if (Directory.Exists(fixture.FullName))
                Directory.Delete(fixture.FullName, recursive: true);
        }
    }

    [Fact]
    public async Task Queue_locate_does_not_publish_a_pending_query_after_the_user_changes_it()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset target = Asset("Late target", 315);
        Guid entryId = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entry],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entryId]);
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            new StoredSession(binding, new(1, snapshot)));
        var metadataReady =
            new TaskCompletionSource<
                IReadOnlyList<LibraryAudioQueueMetadataDto>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var query = new QueueMetadataQuery(
            [],
            (_, cancellationToken) =>
                metadataReady.Task.WaitAsync(cancellationToken));
        var dispatcher = new ControlledDispatcher();
        var viewModel = new AudioPlayerViewModel(
            dispatcher,
            UiStringTestData.Library(),
            new Provider(session),
            query);
        viewModel.UpdateLibraryBrowseWindow([], null);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount == 1
                && viewModel.QueueRows.Count == 1,
            token);

        viewModel.QueueLocateQuery = "TraceFold QA";
        viewModel.SearchQueueLocateCommand.Execute(null);
        Assert.Contains(
            "正在载入",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);

        viewModel.QueueLocateQuery = "Different query";
        metadataReady.SetResult(
        [
            Metadata(target.Card, "TraceFold QA")
        ]);
        while (!viewModel.QueueRows.Single().Subtitle.Contains(
                   "TraceFold QA",
                   StringComparison.Ordinal))
        {
            await WaitUntilAsync(
                () => dispatcher.PendingCount > 0,
                token);
            dispatcher.Drain();
        }
        dispatcher.Drain();

        Assert.Single(viewModel.QueueRows);
        Assert.Contains(
            "TraceFold QA",
            viewModel.QueueRows[0].Subtitle,
            StringComparison.Ordinal);
        Assert.Empty(viewModel.QueueLocateResults);
        Assert.False(viewModel.HasQueueLocateResults);
        Assert.DoesNotContain(
            "找到",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Queue_locate_reports_unavailable_metadata_instead_of_a_false_empty_result()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset target = Asset("Missing metadata track", 317);
        Guid entryId = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entry],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entryId]);
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            new StoredSession(binding, new(1, snapshot)));
        var query = new QueueMetadataQuery([]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        viewModel.UpdateLibraryBrowseWindow([], null);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount == 1
                && viewModel.QueueRows.Count == 1,
            token);

        viewModel.QueueLocateQuery = "TraceFold QA";
        viewModel.SearchQueueLocateCommand.Execute(null);

        Assert.Empty(viewModel.QueueLocateResults);
        Assert.False(viewModel.HasQueueLocateResults);
        Assert.Contains(
            "无法可靠确认",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Queue_locate_keeps_confirmed_matches_when_another_entry_metadata_is_permanently_missing()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset known = Asset("Known match", 318);
        AudioAsset missing = Asset("Metadata missing", 319);
        Guid knownEntry = Guid.NewGuid();
        Guid missingEntry = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry[] entries =
        [
            new(
                knownEntry,
                new AudioAssetReference(
                    known.Card.Id,
                    known.Card.MetadataVersion)),
            new(
                missingEntry,
                new AudioAssetReference(
                    missing.Card.Id,
                    missing.Card.MetadataVersion))
        ];
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            entries,
            knownEntry,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [knownEntry, missingEntry]);
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            new StoredSession(binding, new(1, snapshot)));
        var query = new QueueMetadataQuery(
        [
            Metadata(known.Card, "TraceFold QA")
        ]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        viewModel.UpdateLibraryBrowseWindow([], null);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount >= 2
                && viewModel.QueueRows.Count == 2
                && viewModel.QueueRows[0].Subtitle.Contains(
                    "TraceFold QA",
                    StringComparison.Ordinal),
            token);

        viewModel.QueueLocateQuery = "TraceFold QA";
        viewModel.SearchQueueLocateCommand.Execute(null);

        AudioQueueLocateResult result =
            Assert.Single(viewModel.QueueLocateResults);
        Assert.Equal(knownEntry, result.EntryId);
        Assert.True(viewModel.TryResolveQueueLocateTarget(
            result,
            out AudioQueueRow row));
        Assert.Equal(knownEntry, row.EntryId);
        Assert.Contains(
            "结果可能不完整",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "1 个队列条目",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);
        Assert.False(viewModel.CanShowMoreQueueLocate);
    }

    [Fact]
    public async Task Queue_locate_keeps_a_known_match_while_metadata_is_pending_and_ends_loading_on_failure()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset known = Asset("Known visible match", 320);
        AudioAsset unresolved = Asset("Unavailable metadata", 321);
        Guid knownEntry = Guid.NewGuid();
        Guid unresolvedEntry = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry[] entries =
        [
            new(
                knownEntry,
                new AudioAssetReference(
                    known.Card.Id,
                    known.Card.MetadataVersion)),
            new(
                unresolvedEntry,
                new AudioAssetReference(
                    unresolved.Card.Id,
                    unresolved.Card.MetadataVersion))
        ];
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            entries,
            knownEntry,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [knownEntry, unresolvedEntry]);
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            new StoredSession(binding, new(1, snapshot)));
        var metadata =
            new TaskCompletionSource<
                IReadOnlyList<LibraryAudioQueueMetadataDto>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var query = new QueueMetadataQuery(
            [],
            (_, cancellationToken) =>
                metadata.Task.WaitAsync(cancellationToken));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        LibraryAssetDto visibleKnown = known.Card with
        {
            AudioMetadata = new AudioTechnicalMetadata(
                Album: null,
                AlbumArtist: null,
                Artist: new AudioTagMetadata(
                    "TraceFold QA",
                    AudioMetadataOrigin.FfprobeStreamTags),
                Track: null,
                Disc: null,
                Year: null,
                Duration: TimeSpan.FromSeconds(8),
                Bitrate: null,
                CodecName: "pcm_s16le",
                SampleRate: 16000,
                Channels: 1)
        };
        viewModel.UpdateLibraryBrowseWindow([visibleKnown], null);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount == 1
                && viewModel.QueueRows.Count == 2
                && viewModel.QueueRows[0].Subtitle.Contains(
                    "TraceFold QA",
                    StringComparison.Ordinal),
            token);

        viewModel.QueueLocateQuery = "TraceFold QA";
        viewModel.SearchQueueLocateCommand.Execute(null);

        AudioQueueLocateResult knownResult =
            Assert.Single(viewModel.QueueLocateResults);
        Assert.Equal(knownEntry, knownResult.EntryId);
        Assert.Contains(
            "正在载入",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);

        metadata.SetException(new IOException("Synthetic metadata failure."));
        await WaitUntilAsync(
            () => viewModel.QueueLocateStatusMessage.Contains(
                "结果可能不完整",
                StringComparison.Ordinal),
            token);

        knownResult = Assert.Single(viewModel.QueueLocateResults);
        Assert.Equal(knownEntry, knownResult.EntryId);
        Assert.DoesNotContain(
            "正在载入",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Queue_locate_pending_query_does_not_publish_after_transport_is_sealed()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset target = Asset("Sealed pending target", 322);
        Guid entryId = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entry],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entryId]);
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            new StoredSession(binding, new(1, snapshot)));
        var metadataReady =
            new TaskCompletionSource<
                IReadOnlyList<LibraryAudioQueueMetadataDto>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var query = new QueueMetadataQuery(
            [],
            (_, cancellationToken) =>
                metadataReady.Task.WaitAsync(cancellationToken));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        viewModel.UpdateLibraryBrowseWindow([], null);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount == 1
                && viewModel.QueueRows.Count == 1,
            token);

        viewModel.QueueLocateQuery = "TraceFold QA";
        viewModel.SearchQueueLocateCommand.Execute(null);
        Assert.Contains(
            "正在载入",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);

        viewModel.SealTransportPresentation();
        metadataReady.TrySetResult(
        [
            Metadata(target.Card, "TraceFold QA")
        ]);
        await session.CloseAsync(token);

        Assert.Empty(viewModel.QueueLocateResults);
        Assert.False(viewModel.HasQueueLocateResults);
        Assert.DoesNotContain(
            "找到",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Queue_locate_keeps_current_queue_metadata_when_a_visible_page_has_an_older_version()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset target = Asset("定位填充曲 33", 316);
        Guid entryId = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entry],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entryId]);
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            new StoredSession(binding, new(1, snapshot)));
        var query = new QueueMetadataQuery(
        [
            Metadata(
                target.Card,
                "TraceFold QA",
                songTitle: "Lantern Song")
        ]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        viewModel.UpdateLibraryBrowseWindow([], null);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 1
                && viewModel.QueueRows[0].Subtitle.Contains(
                    "TraceFold QA",
                    StringComparison.Ordinal),
            token);

        LibraryAssetDto staleCard = target.Card with
        {
            MetadataVersion = target.Card.MetadataVersion - 1,
            AudioMetadata = new AudioTechnicalMetadata(
                Album: null,
                AlbumArtist: null,
                Artist: new AudioTagMetadata(
                    "Old Artist",
                    AudioMetadataOrigin.FfprobeStreamTags),
                Track: null,
                Disc: null,
                Year: null,
                Duration: TimeSpan.FromSeconds(8),
                Bitrate: null,
                CodecName: "pcm_s16le",
                SampleRate: 16000,
                Channels: 1)
        };
        viewModel.UpdateLibraryBrowseWindow([staleCard], null);
        await viewModel.DrainTransportPresentationAsync(token);

        viewModel.QueueLocateQuery = "Lantern Song";
        viewModel.SearchQueueLocateCommand.Execute(null);

        AudioQueueLocateResult result =
            Assert.Single(viewModel.QueueLocateResults);
        Assert.Equal(entryId, result.EntryId);
        Assert.Contains(
            "TraceFold QA",
            viewModel.QueueRows.Single().Subtitle,
            StringComparison.Ordinal);
        Assert.Equal("Lantern Song", viewModel.QueueRows.Single().SongTitle);
        Assert.Contains(
            "Lantern Song",
            viewModel.QueueRows.Single().SongTitleText,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Old Artist",
            viewModel.QueueRows.Single().Subtitle,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_metadata_version_cannot_revive_an_empty_embedded_title()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset target = Asset("Same Horizon", 317);
        Guid entryId = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entry],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entryId]);
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(binding),
            player,
            new StoredSession(binding, new(1, snapshot)));
        int metadataCalls = 0;
        var query = new QueueMetadataQuery(
            [],
            (ids, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                int call = Interlocked.Increment(ref metadataCalls);
                LibraryAudioQueueMetadataDto row = call == 1
                    ? Metadata(
                        target.Card,
                        "Anchor Artist",
                        "Shared Album",
                        "Lantern Song")
                    : new(
                        target.Card.Id,
                        target.Card.MetadataVersion + 1,
                        target.Card.DisplayName,
                        "Anchor Artist",
                        "Shared Album",
                        true,
                        null);
                return Task.FromResult<
                    IReadOnlyList<LibraryAudioQueueMetadataDto>>([row]);
            });
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 1
                && viewModel.QueueRows[0].QueueMetadataResolved,
            token);

        viewModel.QueueLocateQuery = "Lantern Song";
        viewModel.SearchQueueLocateCommand.Execute(null);
        AudioQueueLocateResult oldResult =
            Assert.Single(viewModel.QueueLocateResults);
        Assert.Equal(entryId, oldResult.EntryId);

        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        await session.SetQueueAsync(
            [
                new AudioQueueEntry(
                    entryId,
                    new AudioAssetReference(
                        target.Card.Id,
                        target.Card.MetadataVersion + 1))
            ],
            entryId,
            token);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 1
                && viewModel.QueueRows[0].QueueMetadataResolved,
            token);

        Assert.Null(viewModel.QueueRows[0].SongTitle);
        viewModel.QueueLocateQuery = "Lantern Song";
        viewModel.SearchQueueLocateCommand.Execute(null);
        Assert.Empty(viewModel.QueueLocateResults);
        Assert.False(viewModel.TryResolveQueueLocateTarget(
            oldResult,
            out _));
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(2, metadataCalls);
    }

    [Fact]
    public async Task Queue_locate_show_more_reaches_later_current_queue_matches_without_replaying()
    {
        AudioAsset[] assets = Enumerable.Range(0, 25)
            .Select(index => Asset(
                $"Matching title {index + 1}",
                100 + index))
            .ToArray();
        AudioQueueEntry[] entries = assets
            .Select(asset => new AudioQueueEntry(
                Guid.NewGuid(),
                new AudioAssetReference(
                    asset.Card.Id,
                    asset.Card.MetadataVersion)))
            .ToArray();
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player);
        await session.SetQueueAsync(
            entries,
            entries[0].EntryId,
            TestContext.Current.CancellationToken);
        var query = new QueueMetadataQuery(
            assets.Select(asset =>
                Metadata(asset.Card, "Shared Artist")).ToArray());
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        await viewModel.InitializeAsync(
            TestContext.Current.CancellationToken);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 25
                && viewModel.QueueRows.All(row =>
                    row.Subtitle.Contains(
                        "Shared Artist",
                        StringComparison.Ordinal)),
            TestContext.Current.CancellationToken);

        viewModel.QueueLocateQuery = "Shared Artist";
        int metadataCalls = query.CallCount;
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        AudioSessionState before = session.GetState();
        viewModel.SearchQueueLocateCommand.Execute(null);

        Assert.Equal(20, viewModel.QueueLocateResults.Count);
        Assert.Equal(
            entries.Take(20).Select(entry => entry.EntryId),
            viewModel.QueueLocateResults.Select(result => result.EntryId));
        Assert.Contains(
            "已显示 20/25",
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);
        Assert.True(viewModel.CanShowMoreQueueLocate);
        Assert.Equal(
            Visibility.Visible,
            viewModel.QueueLocateShowMoreVisibility);

        viewModel.ShowMoreQueueLocateCommand.Execute(null);

        Assert.Equal(25, viewModel.QueueLocateResults.Count);
        Assert.Equal(
            entries.Select(entry => entry.EntryId),
            viewModel.QueueLocateResults.Select(result => result.EntryId));
        Assert.Equal(
            "队列第 21/25 项",
            viewModel.QueueLocateResults[20].PositionText);
        Assert.Equal(
            "队列第 25/25 项",
            viewModel.QueueLocateResults[^1].PositionText);
        Assert.Equal(
            "找到 25 个匹配的队列条目。",
            viewModel.QueueLocateStatusMessage);
        Assert.False(viewModel.CanShowMoreQueueLocate);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.QueueLocateShowMoreVisibility);
        Assert.True(viewModel.TryResolveQueueLocateTarget(
            viewModel.QueueLocateResults[20],
            out AudioQueueRow located));
        Assert.Equal(entries[20].EntryId, located.EntryId);
        Assert.Equal(metadataCalls, query.CallCount);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        AudioSessionState after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(before.Queue.CurrentEntryId, after.Queue.CurrentEntryId);
        Assert.Equal(before.State, after.State);
        Assert.Equal(before.Position, after.Position);

        viewModel.SealTransportPresentation();
        Assert.False(viewModel.TryResolveQueueLocateTarget(
            viewModel.QueueLocateResults[20],
            out _));
    }

    [Fact]
    public async Task Queue_locate_show_more_keeps_duplicate_assets_distinct_by_entry_id()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset repeated = Asset("Repeated asset", 211);
        AudioQueueEntry[] entries = Enumerable.Range(0, 25)
            .Select(_ => new AudioQueueEntry(
                Guid.NewGuid(),
                new AudioAssetReference(
                    repeated.Card.Id,
                    repeated.Card.MetadataVersion)))
            .ToArray();
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player());
        await session.SetQueueAsync(
            entries,
            entries[0].EntryId,
            TestContext.Current.CancellationToken);
        var query = new QueueMetadataQuery(
            [Metadata(repeated.Card, "Repeated Artist")]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        await viewModel.InitializeAsync(
            TestContext.Current.CancellationToken);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 25
                && viewModel.QueueRows.All(row =>
                    row.Subtitle.Contains(
                        "Repeated Artist",
                        StringComparison.Ordinal)),
            TestContext.Current.CancellationToken);

        viewModel.QueueLocateQuery = "Repeated Artist";
        viewModel.SearchQueueLocateCommand.Execute(null);
        viewModel.ShowMoreQueueLocateCommand.Execute(null);

        Assert.Equal(
            entries.Select(entry => entry.EntryId),
            viewModel.QueueLocateResults.Select(result => result.EntryId));
        Assert.Equal(
            25,
            viewModel.QueueLocateResults
                .Select(result => result.EntryId)
                .Distinct()
                .Count());
        Assert.Equal(
            "队列第 21/25 项",
            viewModel.QueueLocateResults[20].PositionText);
        Assert.True(viewModel.TryResolveQueueLocateTarget(
            viewModel.QueueLocateResults[20],
            out AudioQueueRow located));
        Assert.Equal(entries[20].EntryId, located.EntryId);
        Assert.Same(
            viewModel.QueueRows[20],
            located);
        Assert.False(viewModel.QueueLocateResults[0].CanSwitchToTrack);
        Assert.True(viewModel.QueueLocateResults[20].CanSwitchToTrack);
        AudioSessionState beforeSwitch = session.GetState();

        bool switched = await viewModel.SwitchToQueueLocateResultAsync(
            viewModel.QueueLocateResults[20],
            token);

        AudioSessionState afterSwitch = session.GetState();
        Assert.True(switched);
        Assert.Equal(entries[20].EntryId, afterSwitch.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, afterSwitch.State);
        Assert.True(afterSwitch.QueueRevision > beforeSwitch.QueueRevision);
        Assert.Equal(
            entries.Select(entry => entry.EntryId),
            afterSwitch.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(entries[20].EntryId, viewModel.CurrentEntryId);
        Assert.Equal(
            AudioPlaybackState.Paused,
            viewModel.GetTransportPresentation().State);
        Assert.Empty(viewModel.QueueLocateResults);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Queue_locate_switch_selects_exact_duplicate_entry_and_preserves_transport_state(
        bool playTarget)
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset repeated = Asset("Same Horizon", 421);
        AudioQueueEntry[] entries = Enumerable.Range(0, 3)
            .Select(_ => new AudioQueueEntry(
                Guid.NewGuid(),
                new AudioAssetReference(
                    repeated.Card.Id,
                    repeated.Card.MetadataVersion)))
            .ToArray();
        QueueSwitchFixture fixture = await QueueSwitchFixtureAsync(
            entries,
            entries[0].EntryId,
            [Metadata(repeated.Card, "Shared Artist")],
            token);
        await fixture.Session.PlayAsync(token);
        if (!playTarget)
        {
            await fixture.Session.PauseAsync(token);
        }
        AudioTransportTicket rateTicket =
            Assert.IsType<AudioTransportTicket>(
                fixture.Session.TryCreateTransportTicket());
        await fixture.Session.SetPlaybackRateAsync(
            rateTicket,
            1.25,
            token);
        await fixture.Session.SetVolumeAsync(
            0.4,
            isMuted: true,
            token);
        fixture.Dispatcher.Drain();

        fixture.ViewModel.QueueLocateQuery = "Same Horizon";
        fixture.ViewModel.SearchQueueLocateCommand.Execute(null);

        Assert.Equal(3, fixture.ViewModel.QueueLocateResults.Count);
        AudioQueueLocateResult currentResult =
            fixture.ViewModel.QueueLocateResults[0];
        AudioQueueLocateResult target =
            fixture.ViewModel.QueueLocateResults[1];
        Assert.False(currentResult.CanSwitchToTrack);
        Assert.True(target.CanSwitchToTrack);
        Assert.Equal(
            "切到此曲：队列第 2/3 项，Same Horizon",
            target.SwitchToTrackAccessibleName);
        Assert.NotEqual(
            currentResult.SwitchToTrackAccessibleName,
            target.SwitchToTrackAccessibleName);

        AudioSessionState before = fixture.Session.GetState();
        int openCalls = fixture.Access.OpenCalls;
        int prepareCalls = fixture.Player.PrepareCalls;
        int playCalls = fixture.Player.PlayCalls;
        int stopCalls = fixture.Player.StopCalls;
        Assert.False(await fixture.ViewModel
            .SwitchToQueueLocateResultAsync(currentResult, token));
        fixture.Dispatcher.Drain();
        AudioSessionState afterCurrent = fixture.Session.GetState();
        Assert.Equal(before.QueueRevision, afterCurrent.QueueRevision);
        Assert.Equal(before.Queue.CurrentEntryId, afterCurrent.Queue.CurrentEntryId);
        Assert.Equal(openCalls, fixture.Access.OpenCalls);
        Assert.Equal(prepareCalls, fixture.Player.PrepareCalls);
        Assert.Equal(playCalls, fixture.Player.PlayCalls);
        Assert.Equal(stopCalls, fixture.Player.StopCalls);
        Assert.Equal(3, fixture.ViewModel.QueueLocateResults.Count);

        bool switched = await fixture.ViewModel
            .SwitchToQueueLocateResultAsync(target, token);
        fixture.Dispatcher.Drain();

        AudioSessionState after = fixture.Session.GetState();
        Assert.True(switched);
        Assert.Equal(target.EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(
            playTarget
                ? AudioPlaybackState.Playing
                : AudioPlaybackState.Paused,
            after.State);
        Assert.True(after.QueueRevision > before.QueueRevision);
        Assert.Equal(
            entries.Select(entry => entry.EntryId),
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(0.4, after.Volume);
        Assert.True(after.IsMuted);
        Assert.Equal(1.25, after.PlaybackRate);
        Assert.Equal(openCalls + (playTarget ? 1 : 0), fixture.Access.OpenCalls);
        Assert.Equal(
            prepareCalls + (playTarget ? 1 : 0),
            fixture.Player.PrepareCalls);
        Assert.Equal(
            playCalls + (playTarget ? 1 : 0),
            fixture.Player.PlayCalls);
        Assert.Equal(stopCalls + 1, fixture.Player.StopCalls);
        Assert.Equal(target.EntryId, fixture.ViewModel.CurrentEntryId);
        Assert.Equal(
            playTarget
                ? AudioPlaybackState.Playing
                : AudioPlaybackState.Paused,
            fixture.ViewModel.GetTransportPresentation().State);
        AudioQueueRow currentRow = fixture.ViewModel.QueueRows.Single(row =>
            row.EntryId == target.EntryId);
        Assert.True(currentRow.IsCurrent);
        Assert.Empty(fixture.ViewModel.QueueLocateResults);
    }

    [Fact]
    public async Task Queue_locate_switch_rejects_equal_looking_old_result_and_removed_target()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset first = Asset("Same Horizon", 422);
        AudioAsset second = Asset("Same Horizon", 423);
        AudioAsset third = Asset("Different title", 424);
        AudioQueueEntry[] entries =
        [
            new(
                Guid.NewGuid(),
                new AudioAssetReference(
                    first.Card.Id,
                    first.Card.MetadataVersion)),
            new(
                Guid.NewGuid(),
                new AudioAssetReference(
                    second.Card.Id,
                    second.Card.MetadataVersion)),
            new(
                Guid.NewGuid(),
                new AudioAssetReference(
                    third.Card.Id,
                    third.Card.MetadataVersion))
        ];
        QueueSwitchFixture fixture = await QueueSwitchFixtureAsync(
            entries,
            entries[0].EntryId,
            [
                Metadata(first.Card, "Shared Artist"),
                Metadata(second.Card, "Shared Artist"),
                Metadata(third.Card, "Shared Artist")
            ],
            token);
        AudioPlayerViewModel viewModel = fixture.ViewModel;
        viewModel.QueueLocateQuery = "Same Horizon";
        viewModel.SearchQueueLocateCommand.Execute(null);
        AudioQueueLocateResult oldTarget =
            viewModel.QueueLocateResults[1];
        viewModel.QueueLocateQuery = "Different title";
        viewModel.SearchQueueLocateCommand.Execute(null);
        viewModel.QueueLocateQuery = "Same Horizon";
        viewModel.SearchQueueLocateCommand.Execute(null);
        AudioQueueLocateResult replacement =
            viewModel.QueueLocateResults[1];

        Assert.NotSame(oldTarget, replacement);
        Assert.Equal(oldTarget, replacement);
        AudioSessionState beforeOld = fixture.Session.GetState();
        int openCalls = fixture.Access.OpenCalls;
        int prepareCalls = fixture.Player.PrepareCalls;
        int playCalls = fixture.Player.PlayCalls;
        int stopCalls = fixture.Player.StopCalls;
        Assert.False(await viewModel.SwitchToQueueLocateResultAsync(
            oldTarget,
            token));
        fixture.Dispatcher.Drain();
        AudioSessionState afterOld = fixture.Session.GetState();
        Assert.Equal(beforeOld.QueueRevision, afterOld.QueueRevision);
        Assert.Equal(beforeOld.Queue.CurrentEntryId, afterOld.Queue.CurrentEntryId);
        Assert.Equal(openCalls, fixture.Access.OpenCalls);
        Assert.Equal(prepareCalls, fixture.Player.PrepareCalls);
        Assert.Equal(playCalls, fixture.Player.PlayCalls);
        Assert.Equal(stopCalls, fixture.Player.StopCalls);
        Assert.Equal(2, viewModel.QueueLocateResults.Count);

        await fixture.Session.SetQueueAsync(
            [entries[0], entries[2]],
            entries[0].EntryId,
            token);
        await DrainUntilAsync(
            fixture.Dispatcher,
            () => viewModel.QueueRows.Count == 2
                && viewModel.QueueLocateResults.Count == 0,
            token);
        AudioSessionState beforeRemoved = fixture.Session.GetState();
        openCalls = fixture.Access.OpenCalls;
        prepareCalls = fixture.Player.PrepareCalls;
        playCalls = fixture.Player.PlayCalls;
        stopCalls = fixture.Player.StopCalls;

        Assert.False(await viewModel.SwitchToQueueLocateResultAsync(
            replacement,
            token));
        fixture.Dispatcher.Drain();
        AudioSessionState afterRemoved = fixture.Session.GetState();
        Assert.Equal(beforeRemoved.QueueRevision, afterRemoved.QueueRevision);
        Assert.Equal(entries[0].EntryId, afterRemoved.Queue.CurrentEntryId);
        Assert.Equal(openCalls, fixture.Access.OpenCalls);
        Assert.Equal(prepareCalls, fixture.Player.PrepareCalls);
        Assert.Equal(playCalls, fixture.Player.PlayCalls);
        Assert.Equal(stopCalls, fixture.Player.StopCalls);
    }

    [Fact]
    public async Task Queue_locate_switch_rejects_query_round_trip_while_waiting_for_session_gate()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset first = Asset("Same Horizon", 425);
        AudioAsset second = Asset("Same Horizon", 426);
        AudioQueueEntry[] entries =
        [
            new(
                Guid.NewGuid(),
                new AudioAssetReference(
                    first.Card.Id,
                    first.Card.MetadataVersion)),
            new(
                Guid.NewGuid(),
                new AudioAssetReference(
                    second.Card.Id,
                    second.Card.MetadataVersion))
        ];
        QueueSwitchFixture fixture = await QueueSwitchFixtureAsync(
            entries,
            entries[0].EntryId,
            [
                Metadata(first.Card, "Shared Artist"),
                Metadata(second.Card, "Shared Artist")
            ],
            token);
        await fixture.Session.PlayAsync(token);
        fixture.Dispatcher.Drain();
        fixture.ViewModel.QueueLocateQuery = "Same Horizon";
        fixture.ViewModel.SearchQueueLocateCommand.Execute(null);
        AudioQueueLocateResult target =
            fixture.ViewModel.QueueLocateResults[1];
        AudioSessionState before = fixture.Session.GetState();
        int openCalls = fixture.Access.OpenCalls;
        int prepareCalls = fixture.Player.PrepareCalls;
        int playCalls = fixture.Player.PlayCalls;
        int stopCalls = fixture.Player.StopCalls;
        AudioTransportTicket ticket =
            Assert.IsType<AudioTransportTicket>(
                fixture.Session.TryCreateTransportTicket());
        var rateEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Player.PlaybackRateHook =
            async (id, rate, cancellationToken) =>
            {
                _ = id;
                _ = rate;
                rateEntered.TrySetResult();
                await releaseRate.Task.WaitAsync(cancellationToken);
                return new AudioPlaybackRateSettings(1.5);
            };
        Task rate = fixture.Session.SetPlaybackRateAsync(
            ticket,
            1.5,
            token);
        await rateEntered.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);

        Task<bool> switching = fixture.ViewModel
            .SwitchToQueueLocateResultAsync(target, CancellationToken.None);
        await WaitUntilAsync(() => fixture.ViewModel.IsBusy, token);
        fixture.ViewModel.QueueLocateQuery = "Different text";
        fixture.ViewModel.QueueLocateQuery = "Same Horizon";
        releaseRate.SetResult();

        await rate;
        bool switched = await switching;
        fixture.Dispatcher.Drain();
        AudioSessionState after = fixture.Session.GetState();
        Assert.False(switched);
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(before.Queue.CurrentEntryId, after.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(openCalls, fixture.Access.OpenCalls);
        Assert.Equal(prepareCalls, fixture.Player.PrepareCalls);
        Assert.Equal(playCalls, fixture.Player.PlayCalls);
        Assert.Equal(stopCalls, fixture.Player.StopCalls);
        Assert.Empty(fixture.ViewModel.QueueLocateResults);
        Assert.False(fixture.ViewModel.IsBusy);
    }

    [Fact]
    public async Task Queue_locate_switch_acceptance_is_not_revoked_by_later_query_edit()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset first = Asset("Same Horizon", 427);
        AudioAsset second = Asset("Same Horizon", 428);
        AudioQueueEntry[] entries =
        [
            new(
                Guid.NewGuid(),
                new AudioAssetReference(
                    first.Card.Id,
                    first.Card.MetadataVersion)),
            new(
                Guid.NewGuid(),
                new AudioAssetReference(
                    second.Card.Id,
                    second.Card.MetadataVersion))
        ];
        QueueSwitchFixture fixture = await QueueSwitchFixtureAsync(
            entries,
            entries[0].EntryId,
            [
                Metadata(first.Card, "Shared Artist"),
                Metadata(second.Card, "Shared Artist")
            ],
            token);
        await fixture.Session.PlayAsync(token);
        fixture.Dispatcher.Drain();
        fixture.ViewModel.QueueLocateQuery = "Same Horizon";
        fixture.ViewModel.SearchQueueLocateCommand.Execute(null);
        AudioQueueLocateResult target =
            fixture.ViewModel.QueueLocateResults[1];
        int playCalls = fixture.Player.PlayCalls;
        var playGate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Player.PlayGate = playGate;
        AudioSessionState before = fixture.Session.GetState();

        Task<bool> switching = fixture.ViewModel
            .SwitchToQueueLocateResultAsync(target, CancellationToken.None);
        await WaitUntilAsync(
            () => fixture.ViewModel.IsBusy
                && fixture.Player.PlayCalls > playCalls
                && fixture.Session.GetState().Queue.CurrentEntryId
                    == target.EntryId,
            token);
        fixture.ViewModel.QueueLocateQuery = "Edited after acceptance";
        playGate.SetResult();

        bool switched = await switching;
        fixture.Dispatcher.Drain();
        AudioSessionState after = fixture.Session.GetState();
        Assert.True(switched);
        Assert.Equal(target.EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.True(after.QueueRevision > before.QueueRevision);
        Assert.Equal(
            entries.Select(entry => entry.EntryId),
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal("Edited after acceptance", fixture.ViewModel.QueueLocateQuery);
        Assert.Equal(target.EntryId, fixture.ViewModel.CurrentEntryId);
        Assert.Empty(fixture.ViewModel.QueueLocateResults);
    }

    [Fact]
    public async Task Queue_locate_switch_rechecks_queue_revision_after_waiting_for_session_gate()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset first = Asset("Shared Artist 1", 429);
        AudioAsset second = Asset("Shared Artist 2", 430);
        AudioAsset third = Asset("Shared Artist 3", 431);
        AudioAsset[] assets = [first, second, third];
        AudioQueueEntry[] entries = assets
            .Select(asset => new AudioQueueEntry(
                Guid.NewGuid(),
                new AudioAssetReference(
                    asset.Card.Id,
                    asset.Card.MetadataVersion)))
            .ToArray();
        QueueSwitchFixture fixture = await QueueSwitchFixtureAsync(
            entries,
            entries[0].EntryId,
            assets.Select(asset =>
                Metadata(asset.Card, "Shared Artist")).ToArray(),
            token);
        await fixture.Session.PlayAsync(token);
        fixture.Dispatcher.Drain();
        fixture.ViewModel.QueueLocateQuery = "Shared Artist";
        fixture.ViewModel.SearchQueueLocateCommand.Execute(null);
        AudioQueueLocateResult target =
            fixture.ViewModel.QueueLocateResults[1];
        AudioSessionState before = fixture.Session.GetState();
        int openCalls = fixture.Access.OpenCalls;
        int prepareCalls = fixture.Player.PrepareCalls;
        int playCalls = fixture.Player.PlayCalls;
        int stopCalls = fixture.Player.StopCalls;
        AudioTransportTicket ticket =
            Assert.IsType<AudioTransportTicket>(
                fixture.Session.TryCreateTransportTicket());
        var rateEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Player.PlaybackRateHook =
            async (id, rate, cancellationToken) =>
            {
                _ = id;
                _ = rate;
                rateEntered.TrySetResult();
                await releaseRate.Task.WaitAsync(cancellationToken);
                return new AudioPlaybackRateSettings(1.5);
            };
        Task rate = fixture.Session.SetPlaybackRateAsync(
            ticket,
            1.5,
            token);
        await rateEntered.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        Task reorder = fixture.Session.SetQueueAsync(
            [entries[0], entries[2], entries[1]],
            entries[0].EntryId,
            token);
        Task<bool> switching = fixture.ViewModel
            .SwitchToQueueLocateResultAsync(target, CancellationToken.None);
        await WaitUntilAsync(() => fixture.ViewModel.IsBusy, token);
        releaseRate.SetResult();

        await rate;
        await reorder;
        bool switched = await switching;
        await DrainUntilAsync(
            fixture.Dispatcher,
            () => fixture.ViewModel.QueueRows.Count == 3
                && fixture.ViewModel.QueueRows[2].EntryId
                    == target.EntryId,
            token);
        AudioSessionState after = fixture.Session.GetState();
        Assert.False(switched);
        Assert.Equal(entries[0].EntryId, after.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Playing, after.State);
        Assert.Equal(before.QueueRevision + 1, after.QueueRevision);
        Assert.Equal(
            [entries[0].EntryId, entries[2].EntryId, entries[1].EntryId],
            after.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(openCalls, fixture.Access.OpenCalls);
        Assert.Equal(prepareCalls, fixture.Player.PrepareCalls);
        Assert.Equal(playCalls, fixture.Player.PlayCalls);
        Assert.Equal(stopCalls, fixture.Player.StopCalls);
        Assert.Empty(fixture.ViewModel.QueueLocateResults);
    }

    [Fact]
    public async Task Queue_locate_switch_rejects_sealed_host_while_another_host_remains_usable()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset first = Asset("Old host first", 432);
        AudioAsset second = Asset("Old host second", 433);
        AudioQueueEntry[] oldEntries =
        [
            new(
                Guid.NewGuid(),
                new AudioAssetReference(
                    first.Card.Id,
                    first.Card.MetadataVersion)),
            new(
                Guid.NewGuid(),
                new AudioAssetReference(
                    second.Card.Id,
                    second.Card.MetadataVersion))
        ];
        QueueSwitchFixture oldFixture = await QueueSwitchFixtureAsync(
            oldEntries,
            oldEntries[0].EntryId,
            [
                Metadata(first.Card, "Old host artist"),
                Metadata(second.Card, "Old host artist")
            ],
            token);
        await oldFixture.Session.PlayAsync(token);
        oldFixture.Dispatcher.Drain();
        oldFixture.ViewModel.QueueLocateQuery = "Old host";
        oldFixture.ViewModel.SearchQueueLocateCommand.Execute(null);
        AudioQueueLocateResult oldTarget =
            oldFixture.ViewModel.QueueLocateResults[1];
        AudioSessionState beforeOld = oldFixture.Session.GetState();
        int openCalls = oldFixture.Access.OpenCalls;
        int prepareCalls = oldFixture.Player.PrepareCalls;
        int playCalls = oldFixture.Player.PlayCalls;
        AudioTransportTicket ticket =
            Assert.IsType<AudioTransportTicket>(
                oldFixture.Session.TryCreateTransportTicket());
        var rateEntered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRate = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        oldFixture.Player.PlaybackRateHook =
            async (id, rate, cancellationToken) =>
            {
                _ = id;
                _ = rate;
                rateEntered.TrySetResult();
                await releaseRate.Task.WaitAsync(cancellationToken);
                return new AudioPlaybackRateSettings(1.5);
            };
        Task rate = oldFixture.Session.SetPlaybackRateAsync(
            ticket,
            1.5,
            token);
        await rateEntered.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);

        Task<bool> oldSwitching = oldFixture.ViewModel
            .SwitchToQueueLocateResultAsync(oldTarget, CancellationToken.None);
        await WaitUntilAsync(() => oldFixture.ViewModel.IsBusy, token);
        oldFixture.ViewModel.SealTransportPresentation();
        releaseRate.SetResult();
        await rate;
        bool oldSwitched = await oldSwitching;
        AudioSessionState afterOld = oldFixture.Session.GetState();
        Assert.False(oldSwitched);
        Assert.Equal(beforeOld.QueueRevision, afterOld.QueueRevision);
        Assert.Equal(oldEntries[0].EntryId, afterOld.Queue.CurrentEntryId);
        Assert.Equal(openCalls, oldFixture.Access.OpenCalls);
        Assert.Equal(prepareCalls, oldFixture.Player.PrepareCalls);
        Assert.Equal(playCalls, oldFixture.Player.PlayCalls);
        Assert.False(oldFixture.ViewModel.IsBusy);

        AudioAsset third = Asset("New host first", 434);
        AudioAsset fourth = Asset("New host second", 435);
        AudioQueueEntry[] newEntries =
        [
            new(
                Guid.NewGuid(),
                new AudioAssetReference(
                    third.Card.Id,
                    third.Card.MetadataVersion)),
            new(
                Guid.NewGuid(),
                new AudioAssetReference(
                    fourth.Card.Id,
                    fourth.Card.MetadataVersion))
        ];
        QueueSwitchFixture newFixture = await QueueSwitchFixtureAsync(
            newEntries,
            newEntries[0].EntryId,
            [
                Metadata(third.Card, "New host artist"),
                Metadata(fourth.Card, "New host artist")
            ],
            token);
        newFixture.ViewModel.QueueLocateQuery = "New host";
        newFixture.ViewModel.SearchQueueLocateCommand.Execute(null);
        Assert.True(await newFixture.ViewModel
            .SwitchToQueueLocateResultAsync(
                newFixture.ViewModel.QueueLocateResults[1],
                token));
        newFixture.Dispatcher.Drain();
        Assert.Equal(
            newEntries[1].EntryId,
            newFixture.Session.GetState().Queue.CurrentEntryId);
        Assert.Equal(oldEntries[0].EntryId, afterOld.Queue.CurrentEntryId);
    }

    [Fact]
    public async Task Same_version_song_title_change_invalidates_old_locator_snapshot()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset repeated = Asset("Same Horizon", 212);
        AudioQueueEntry[] entries = Enumerable.Range(0, 25)
            .Select(_ => new AudioQueueEntry(
                Guid.NewGuid(),
                new AudioAssetReference(
                    repeated.Card.Id,
                    repeated.Card.MetadataVersion)))
            .ToArray();
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player);
        await session.SetQueueAsync(
            entries,
            entries[0].EntryId,
            token);
        var query = new QueueMetadataQuery(
        [
            Metadata(
                repeated.Card,
                "Shared Artist",
                "Shared Album",
                "Lantern Song")
        ]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 25
                && viewModel.QueueRows.All(row =>
                    row.SongTitle == "Lantern Song"),
            token);

        viewModel.QueueLocateQuery = "Lantern Song";
        viewModel.SearchQueueLocateCommand.Execute(null);
        Assert.Equal(20, viewModel.QueueLocateResults.Count);
        AudioQueueLocateResult oldResult =
            viewModel.QueueLocateResults[0];
        Assert.True(viewModel.CanShowMoreQueueLocate);
        AudioSessionState before = session.GetState();
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;

        LibraryAssetDto changed = repeated.Card with
        {
            AudioMetadata = new AudioTechnicalMetadata(
                Album: null,
                AlbumArtist: null,
                Artist: null,
                Track: null,
                Disc: null,
                Year: null,
                Duration: null,
                Bitrate: null,
                CodecName: null,
                SampleRate: null,
                Channels: null,
                Title: new AudioTagMetadata(
                    "Other Beacon",
                    AudioMetadataOrigin.FfprobeFormatTags))
        };
        viewModel.UpdateLibraryBrowseWindow([changed], null);
        await viewModel.DrainTransportPresentationAsync(token);

        Assert.All(
            viewModel.QueueRows,
            row => Assert.Equal("Other Beacon", row.SongTitle));
        Assert.False(viewModel.CanShowMoreQueueLocate);
        Assert.Empty(viewModel.QueueLocateResults);
        Assert.False(viewModel.TryResolveQueueLocateTarget(
            oldResult,
            out _));

        viewModel.QueueLocateQuery = "Lantern Song";
        viewModel.SearchQueueLocateCommand.Execute(null);
        Assert.Empty(viewModel.QueueLocateResults);
        viewModel.QueueLocateQuery = "Other Beacon";
        viewModel.SearchQueueLocateCommand.Execute(null);
        Assert.Equal(20, viewModel.QueueLocateResults.Count);
        viewModel.ShowMoreQueueLocateCommand.Execute(null);
        Assert.Equal(25, viewModel.QueueLocateResults.Count);
        Assert.Equal(
            entries.Select(entry => entry.EntryId),
            viewModel.QueueLocateResults.Select(result => result.EntryId));

        AudioSessionState after = session.GetState();
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(before.Queue.CurrentEntryId, after.Queue.CurrentEntryId);
        Assert.Equal(before.State, after.State);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
    }

    [Fact]
    public async Task Current_track_exposes_independent_embedded_song_title_without_changing_playback()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset alpha = Asset("Same Horizon", 360);
        AudioAsset beta = Asset("Same Horizon", 361);
        Guid alphaEntry = Guid.NewGuid();
        Guid betaEntry = Guid.NewGuid();
        AudioQueueEntry[] entries =
        [
            new(
                alphaEntry,
                new AudioAssetReference(
                    alpha.Card.Id,
                    alpha.Card.MetadataVersion)),
            new(
                betaEntry,
                new AudioAssetReference(
                    beta.Card.Id,
                    beta.Card.MetadataVersion))
        ];
        AudioSpaceBinding binding = Binding();
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            entries,
            alphaEntry,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [alphaEntry, betaEntry]);
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(binding),
            player,
            new StoredSession(binding, new(1, snapshot)));
        var query = new QueueMetadataQuery(
        [
            Metadata(
                alpha.Card,
                "Quiet Artist",
                "Shared Album",
                "Other Beacon"),
            Metadata(
                beta.Card,
                "Quiet Artist",
                "Shared Album",
                "Lantern Song")
        ]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        viewModel.UpdateLibraryBrowseWindow([], null);

        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 2
                && viewModel.CurrentAssetId == alpha.Card.Id
                && viewModel.QueueRows.All(row =>
                    row.QueueMetadataResolved),
            token);

        PropertyInfo titleProperty = typeof(AudioPlayerViewModel)
            .GetProperty("CurrentSongTitle")!;
        PropertyInfo textProperty = typeof(AudioPlayerViewModel)
            .GetProperty("CurrentSongTitleText")!;
        PropertyInfo visibilityProperty = typeof(AudioPlayerViewModel)
            .GetProperty("CurrentSongTitleVisibility")!;
        Assert.NotNull(titleProperty);
        Assert.NotNull(textProperty);
        Assert.NotNull(visibilityProperty);
        Assert.Equal("Same Horizon", viewModel.CurrentTitle);
        Assert.Equal(
            "Other Beacon",
            titleProperty.GetValue(viewModel));
        Assert.Contains(
            "Other Beacon",
            Assert.IsType<string>(textProperty.GetValue(viewModel)),
            StringComparison.Ordinal);
        Assert.Equal(
            Visibility.Visible,
            visibilityProperty.GetValue(viewModel));
        int songTitleNotifications = 0;
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == "CurrentSongTitle")
            {
                Interlocked.Increment(ref songTitleNotifications);
            }
        };
        player.PublishTick(TimeSpan.FromSeconds(1));
        await viewModel.DrainTransportPresentationAsync(token);
        Assert.Equal(
            0,
            Volatile.Read(ref songTitleNotifications));

        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        LibraryAssetDto equalToDisplay = alpha.Card with
        {
            AudioMetadata = new AudioTechnicalMetadata(
                Album: null,
                AlbumArtist: null,
                Artist: null,
                Track: null,
                Disc: null,
                Year: null,
                Duration: null,
                Bitrate: null,
                CodecName: null,
                SampleRate: null,
                Channels: null,
                Title: new AudioTagMetadata(
                    "Same Horizon",
                    AudioMetadataOrigin.FfprobeFormatTags))
        };
        viewModel.UpdateLibraryBrowseWindow([equalToDisplay], null);
        await viewModel.DrainTransportPresentationAsync(token);
        Assert.Equal(string.Empty, titleProperty.GetValue(viewModel));
        Assert.Equal(
            Visibility.Collapsed,
            visibilityProperty.GetValue(viewModel));

        LibraryAssetDto missingTitle = alpha.Card with
        {
            AudioMetadata = new AudioTechnicalMetadata(
                Album: null,
                AlbumArtist: null,
                Artist: null,
                Track: null,
                Disc: null,
                Year: null,
                Duration: null,
                Bitrate: null,
                CodecName: null,
                SampleRate: null,
                Channels: null,
                Title: null)
        };
        viewModel.UpdateLibraryBrowseWindow([missingTitle], null);
        await viewModel.DrainTransportPresentationAsync(token);
        Assert.Equal(string.Empty, titleProperty.GetValue(viewModel));
        Assert.Equal(
            Visibility.Collapsed,
            visibilityProperty.GetValue(viewModel));

        string longTitle = "歌名😀-{Other}-\r\n"
            + new string('长', 32)
            + "\u2028Tail\u2029End";
        LibraryAssetDto specialTitle = alpha.Card with
        {
            AudioMetadata = new AudioTechnicalMetadata(
                Album: null,
                AlbumArtist: null,
                Artist: null,
                Track: null,
                Disc: null,
                Year: null,
                Duration: null,
                Bitrate: null,
                CodecName: null,
                SampleRate: null,
                Channels: null,
                Title: new AudioTagMetadata(
                    longTitle,
                    AudioMetadataOrigin.FfprobeFormatTags))
        };
        viewModel.UpdateLibraryBrowseWindow([specialTitle], null);
        await viewModel.DrainTransportPresentationAsync(token);
        Assert.Equal(longTitle, titleProperty.GetValue(viewModel));
        Assert.Contains(
            longTitle,
            Assert.IsType<string>(textProperty.GetValue(viewModel)),
            StringComparison.Ordinal);

        viewModel.UpdateLibrarySelection(
            Details(
                beta.Card,
                "Quiet Artist",
                "Shared Album"),
            [alpha.Card, beta.Card]);
        viewModel.UpdateLibraryBrowseWindow([beta.Card], null);
        await viewModel.DrainTransportPresentationAsync(token);
        Assert.Equal(alpha.Card.Id, viewModel.CurrentAssetId);
        Assert.Equal("Same Horizon", viewModel.CurrentTitle);
        Assert.Equal(longTitle, titleProperty.GetValue(viewModel));

        await session.SetQueueAsync(entries, betaEntry, token);
        await WaitUntilAsync(
            () => viewModel.CurrentAssetId == beta.Card.Id
                && StringComparer.Ordinal.Equals(
                    titleProperty.GetValue(viewModel) as string,
                    "Lantern Song"),
            token);

        Assert.Equal("Same Horizon", viewModel.CurrentTitle);
        Assert.Equal(
            "Lantern Song",
            titleProperty.GetValue(viewModel));
        Assert.Contains(
            "Lantern Song",
            Assert.IsType<string>(textProperty.GetValue(viewModel)),
            StringComparison.Ordinal);
        Assert.Equal(
            Visibility.Visible,
            visibilityProperty.GetValue(viewModel));
        Assert.Equal(AudioPlaybackState.Paused, session.GetState().State);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);

        await session.SetQueueAsync(entries, alphaEntry, token);
        await WaitUntilAsync(
            () => viewModel.CurrentAssetId == alpha.Card.Id
                && StringComparer.Ordinal.Equals(
                    titleProperty.GetValue(viewModel) as string,
                    longTitle),
            token);
        Assert.Equal(longTitle, titleProperty.GetValue(viewModel));

        AudioQueueEntry[] versionChangedEntries =
        [
            new(
                alphaEntry,
                new AudioAssetReference(
                    alpha.Card.Id,
                    alpha.Card.MetadataVersion + 1)),
            entries[1]
        ];
        await session.SetQueueAsync(
            versionChangedEntries,
            alphaEntry,
            token);
        string unknownTrack = UiStringTestData.Library().Get(
            UiTextKey.AudioUnknownTrack);
        await WaitUntilAsync(
            () => viewModel.CurrentAssetId == alpha.Card.Id
                && viewModel.CurrentTitle == unknownTrack,
            token);
        Assert.Equal(string.Empty, titleProperty.GetValue(viewModel));
        Assert.Equal(
            Visibility.Collapsed,
            visibilityProperty.GetValue(viewModel));

        await session.SetQueueAsync([], null, token);
        await WaitUntilAsync(
            () => !viewModel.HasCurrentTrack,
            token);
        Assert.Equal(string.Empty, titleProperty.GetValue(viewModel));
        Assert.Equal(
            Visibility.Collapsed,
            visibilityProperty.GetValue(viewModel));
    }

    [Fact]
    public async Task Late_current_title_metadata_cannot_change_a_closed_presentation()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset target = Asset("Same Horizon", 362);
        Guid entryId = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entry],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entryId]);
        var metadataReady =
            new TaskCompletionSource<
                IReadOnlyList<LibraryAudioQueueMetadataDto>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var query = new QueueMetadataQuery(
            [],
            (_, cancellationToken) =>
                metadataReady.Task.WaitAsync(cancellationToken));
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(binding),
            player,
            new StoredSession(binding, new(1, snapshot)));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        viewModel.UpdateLibraryBrowseWindow([], null);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount == 1
                && viewModel.QueueRows.Count == 1,
            token);

        LibraryAssetDto visibleTitle = target.Card with
        {
            AudioMetadata = new AudioTechnicalMetadata(
                Album: null,
                AlbumArtist: null,
                Artist: null,
                Track: null,
                Disc: null,
                Year: null,
                Duration: null,
                Bitrate: null,
                CodecName: null,
                SampleRate: null,
                Channels: null,
                Title: new AudioTagMetadata(
                    "Other Beacon",
                    AudioMetadataOrigin.FfprobeFormatTags))
        };
        viewModel.UpdateLibraryBrowseWindow([visibleTitle], null);
        await WaitUntilAsync(
            () => viewModel.CurrentSongTitle == "Other Beacon"
                && viewModel.CurrentSongTitleVisibility
                    == Visibility.Visible,
            token);

        viewModel.SealTransportPresentation();
        Assert.Equal(string.Empty, viewModel.CurrentSongTitle);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.CurrentSongTitleVisibility);
        metadataReady.TrySetResult(
        [
            Metadata(
                target.Card,
                "Quiet Artist",
                "Shared Album",
                "Other Beacon")
        ]);
        viewModel.UpdateLibraryBrowseWindow([visibleTitle], null);
        player.PublishTick(TimeSpan.FromSeconds(1));
        await session.CloseAsync(token);
        await Task.Delay(100, token);

        Assert.Equal(string.Empty, viewModel.CurrentSongTitle);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.CurrentSongTitleVisibility);
    }

    [Fact]
    public async Task Current_song_title_clears_on_transport_seal_and_cannot_be_revived()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset target = Asset("Same Horizon", 363);
        Guid entryId = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entry],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entryId]);
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            new StoredSession(binding, new(1, snapshot)));
        var query = new QueueMetadataQuery(
        [
            Metadata(
                target.Card,
                "Quiet Artist",
                "Shared Album",
                "Other Beacon")
        ]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        viewModel.UpdateLibraryBrowseWindow([], null);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => viewModel.CurrentSongTitle == "Other Beacon"
                && viewModel.CurrentSongTitleVisibility
                    == Visibility.Visible,
            token);

        viewModel.SealTransportPresentation();
        Assert.Equal(string.Empty, viewModel.CurrentSongTitle);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.CurrentSongTitleVisibility);

        viewModel.UpdateLibraryBrowseWindow(
        [
            target.Card with
            {
                AudioMetadata = new AudioTechnicalMetadata(
                    Album: null,
                    AlbumArtist: null,
                    Artist: null,
                    Track: null,
                    Disc: null,
                    Year: null,
                    Duration: null,
                    Bitrate: null,
                    CodecName: null,
                    SampleRate: null,
                    Channels: null,
                    Title: new AudioTagMetadata(
                        "Other Beacon",
                        AudioMetadataOrigin.FfprobeFormatTags))
            }
        ],
        null);
        await viewModel.DrainTransportPresentationAsync(token);
        Assert.Equal(string.Empty, viewModel.CurrentSongTitle);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.CurrentSongTitleVisibility);
    }

    [Fact]
    public async Task Unfiltered_library_queue_contains_both_same_title_tracks_in_query_order()
    {
        AudioAsset beta = new(
            new LibraryAssetDto(
                Guid.Parse("00000000-0000-0000-0000-000000000944"),
                "Only-B.wav",
                "Same Horizon",
                MediaKind.Audio,
                new DateTimeOffset(2026, 12, 5, 0, 0, 44, TimeSpan.Zero),
                MetadataVersion: 944),
            new string('B', 64));
        AudioAsset alpha = new(
            new LibraryAssetDto(
                Guid.Parse("00000000-0000-0000-0000-000000000943"),
                "Only-A.wav",
                "Same Horizon",
                MediaKind.Audio,
                new DateTimeOffset(2026, 12, 5, 0, 0, 43, TimeSpan.Zero),
                MetadataVersion: 943),
            new string('A', 64));
        AudioAsset[] fillers = Enumerable.Range(1, 42)
            .Select(index => Asset(
                $"Queue filler {index:D2}",
                900 - index))
            .ToArray();
        LibraryAssetDto betaCard = beta.Card with
        {
            AudioMetadata =
                Details(beta.Card, "Artist Beta").AudioMetadata
        };
        LibraryAssetDto alphaCard = alpha.Card with
        {
            AudioMetadata =
                Details(alpha.Card, "Artist Alpha").AudioMetadata
        };
        LibraryAssetDto[] fillerCards = fillers
            .Select(asset => asset.Card with
            {
                AudioMetadata =
                    Details(asset.Card, "Queue Artist").AudioMetadata
            })
            .ToArray();
        LibraryAssetDto[] cards =
        [
            betaCard,
            alphaCard,
            .. fillerCards
        ];
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player());
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(
            TestContext.Current.CancellationToken);
        viewModel.UpdateLibrarySelection(
            Details(alphaCard, "Artist Alpha"),
            cards);

        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 44
                && viewModel.QueueRows[0].Subtitle.Contains(
                    "Artist Beta",
                    StringComparison.Ordinal)
                && viewModel.QueueRows[1].Subtitle.Contains(
                    "Artist Alpha",
                    StringComparison.Ordinal),
            TestContext.Current.CancellationToken);

        Assert.Equal(44, session.GetState().Queue.Entries.Count);
        Assert.Equal(
            [beta.Card.Id, alpha.Card.Id],
            viewModel.QueueRows.Take(2).Select(row => row.EntryId));
        Assert.Equal(
            ["Same Horizon", "Same Horizon"],
            viewModel.QueueRows.Take(2).Select(row => row.Title));
        Assert.Contains(
            "Artist Beta",
            viewModel.QueueRows[0].Subtitle,
            StringComparison.Ordinal);
        Assert.Contains(
            "Artist Alpha",
            viewModel.QueueRows[1].Subtitle,
            StringComparison.Ordinal);

        viewModel.QueueLocateQuery = "Same Horizon";
        viewModel.SearchQueueLocateCommand.Execute(null);

        Assert.Equal(
            [beta.Card.Id, alpha.Card.Id],
            viewModel.QueueLocateResults.Select(result => result.EntryId));
        Assert.Equal(
            ["队列第 1/44 项", "队列第 2/44 项"],
            viewModel.QueueLocateResults.Select(result => result.PositionText));
    }

    [Fact]
    public async Task Library_activity_retries_failed_labels_and_replaces_only_changed_queue_rows()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset alpha = Asset("Alpha 2", 32);
        AudioAsset beta = Asset("Beta 1", 42);
        Guid alphaEntry = Guid.NewGuid();
        Guid betaEntry = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [
                new(
                    alphaEntry,
                    new AudioAssetReference(
                        alpha.Card.Id,
                        alpha.Card.MetadataVersion)),
                new(
                    betaEntry,
                    new AudioAssetReference(
                        beta.Card.Id,
                        beta.Card.MetadataVersion)),
            ],
            alphaEntry,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [alphaEntry, betaEntry]);
        var store = new StoredSession(binding, new(1, snapshot));
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            store);
        LibraryAudioQueueMetadataDto[] currentRows =
        [
            Metadata(alpha.Card, "Old Artist"),
            Metadata(beta.Card, "Beta Artist"),
        ];
        int calls = 0;
        int failLookup = 1;
        var query = new QueueMetadataQuery(
            [],
            (requested, cancellationToken) =>
            {
                int call = Interlocked.Increment(ref calls);
                if (Volatile.Read(ref failLookup) == 1)
                {
                    return Task.FromException<
                        IReadOnlyList<LibraryAudioQueueMetadataDto>>(
                        new IOException("Synthetic metadata failure."));
                }
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult<
                    IReadOnlyList<LibraryAudioQueueMetadataDto>>(
                    currentRows.Where(row =>
                        requested.Contains(row.AssetId))
                        .ToArray());
            });
        var notifier = new LibraryActivityNotifier();
        string unknownTrack = UiStringTestData.Library().Get(
            UiTextKey.AudioUnknownTrack);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query,
            notifier);
        viewModel.UpdateLibraryBrowseWindow([], null);

        await viewModel.InitializeAsync(token);
        Assert.True(viewModel.HasCurrentTrack);
        Assert.Equal(2, viewModel.QueueRows.Count);
        await Task.Delay(100, token);
        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Equal(unknownTrack, viewModel.CurrentTitle);
        int failedCalls = Volatile.Read(ref calls);

        await session.SetPlaybackOptionsAsync(
            AudioRepeatMode.All,
            shuffle: false,
            token);
        await WaitUntilAsync(
            () => viewModel.RepeatMode == AudioRepeatMode.All,
            token);
        Assert.Equal(failedCalls, Volatile.Read(ref calls));

        Volatile.Write(ref failLookup, 0);
        viewModel.UpdateLibraryBrowseWindow([], null);
        await WaitUntilAsync(
            () => Volatile.Read(ref calls) == failedCalls + 1,
            token);
        await WaitUntilAsync(
            () => viewModel.CurrentTitle == "Alpha 2",
            token);

        currentRows =
        [
            Metadata(alpha.Card, "Renamed Artist"),
            Metadata(beta.Card, "Beta Artist"),
        ];
        notifier.Publish(
            LibraryActivityKind.SingleMetadataChanged,
            [alpha.Card.Id]);
        await WaitUntilAsync(
            () => Volatile.Read(ref calls) == failedCalls + 2,
            token);
        await WaitUntilAsync(
            () => viewModel.CurrentTitle == "Alpha 2",
            token);

        Assert.Equal(
            "Beta 1",
            viewModel.QueueRows.Single(row =>
                row.EntryId == betaEntry).Title);

        await session.SetPlaybackOptionsAsync(
            AudioRepeatMode.Off,
            shuffle: false,
            token);
        await WaitUntilAsync(
            () => viewModel.RepeatMode == AudioRepeatMode.Off,
            token);
        Assert.Equal(failedCalls + 2, Volatile.Read(ref calls));

        currentRows = [Metadata(alpha.Card, "Renamed Artist")];
        notifier.Publish(
            LibraryActivityKind.LibraryRecordRemoved,
            [beta.Card.Id]);
        await WaitUntilAsync(
            () => Volatile.Read(ref calls) == failedCalls + 3
                && viewModel.QueueRows.Single(row =>
                    row.EntryId == betaEntry).Title == unknownTrack,
            token);

        Assert.Equal("Alpha 2", viewModel.CurrentTitle);
        Assert.Contains(
            "Renamed Artist",
            viewModel.QueueRows.Single(row =>
                row.EntryId == alphaEntry).Subtitle);
        Assert.Equal(failedCalls + 3, query.CallCount);
    }

    [Fact]
    public async Task Late_queue_label_response_cannot_replace_a_newer_queue_identity_result()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset alpha = Asset("Alpha 2", 52);
        AudioAsset beta = Asset("Beta 1", 62);
        Guid alphaEntry = Guid.NewGuid();
        Guid betaEntry = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [
                new(
                    alphaEntry,
                    new AudioAssetReference(
                        alpha.Card.Id,
                        alpha.Card.MetadataVersion)),
                new(
                    betaEntry,
                    new AudioAssetReference(
                        beta.Card.Id,
                        beta.Card.MetadataVersion)),
            ],
            alphaEntry,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [alphaEntry, betaEntry]);
        var store = new StoredSession(binding, new(1, snapshot));
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            store);
        var firstStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<
            IReadOnlyList<LibraryAudioQueueMetadataDto>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        LibraryAudioQueueMetadataDto[] oldRows =
        [
            Metadata(alpha.Card, "Old Artist"),
            Metadata(beta.Card, "Old Beta Artist"),
        ];
        LibraryAudioQueueMetadataDto[] currentRows =
        [
            Metadata(alpha.Card, "Current Artist"),
            Metadata(beta.Card, "Current Beta Artist"),
        ];
        int calls = 0;
        var query = new QueueMetadataQuery(
            [],
            async (requested, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                int call = Interlocked.Increment(ref calls);
                if (call == 1)
                {
                    firstStarted.TrySetResult();
                    return await releaseFirst.Task;
                }

                return currentRows.Where(row =>
                    requested.Contains(row.AssetId))
                    .ToArray();
            });
        var notifier = new LibraryActivityNotifier();
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query,
            notifier);
        viewModel.UpdateLibraryBrowseWindow([], null);

        await viewModel.InitializeAsync(token);
        await firstStarted.Task.WaitAsync(token);
        notifier.Publish(
            LibraryActivityKind.SingleMetadataChanged,
            [alpha.Card.Id]);
        await WaitUntilAsync(
            () => Volatile.Read(ref calls) == 2
                && viewModel.QueueRows.Count == 2
                && viewModel.QueueRows.All(row =>
                    row.Subtitle.Contains(
                        "Current",
                        StringComparison.Ordinal)),
            token);

        releaseFirst.TrySetResult(oldRows);
        await Task.Delay(25, token);

        Assert.Equal(
            ["Alpha 2", "Beta 1"],
            viewModel.QueueRows.Select(row => row.Title));
        Assert.All(
            viewModel.QueueRows,
            row => Assert.Contains(
                "Current",
                row.Subtitle,
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task Time_text_keeps_measured_formats_and_marks_unknown_independently()
    {
        AudioAsset card = Asset("Measured track", 6);
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.FromResources("zh-Hans"),
            new Provider(session));

        Assert.False(viewModel.HasCurrentTrack);
        Assert.Equal(Visibility.Collapsed, viewModel.PlayerVisibility);
        Assert.Equal("0:00", viewModel.PositionText);
        Assert.Equal("0:00", viewModel.DurationText);

        viewModel.UpdateLibrarySelection(Details(card.Card), [card.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);

        Assert.Equal("0:00", viewModel.PositionText);
        Assert.Equal("1:00", viewModel.DurationText);

        player.PublishObservation(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(65));
        Assert.Equal("0:05", viewModel.PositionText);
        Assert.Equal("1:05", viewModel.DurationText);

        player.PublishObservation(
            AudioPlaybackState.Playing,
            new TimeSpan(1, 2, 3),
            new TimeSpan(2, 3, 4));
        Assert.Equal("1:02:03", viewModel.PositionText);
        Assert.Equal("2:03:04", viewModel.DurationText);

        player.PublishObservation(
            AudioPlaybackState.Playing,
            position: null,
            duration: TimeSpan.FromMinutes(1));
        Assert.Equal("--:--", viewModel.PositionText);
        Assert.Equal("1:00", viewModel.DurationText);

        player.PublishObservation(
            AudioPlaybackState.Playing,
            position: TimeSpan.Zero,
            duration: null);
        Assert.Equal("0:00", viewModel.PositionText);
        Assert.Equal("--:--", viewModel.DurationText);

        player.PublishObservation(
            AudioPlaybackState.Paused,
            position: null,
            duration: null);
        Assert.Equal("--:--", viewModel.PositionText);
        Assert.Equal("--:--", viewModel.DurationText);

        await viewModel.ClearQueueCommand.ExecuteAsync(null);
        Assert.False(viewModel.HasCurrentTrack);
        Assert.Equal("0:00", viewModel.PositionText);
        Assert.Equal("0:00", viewModel.DurationText);
    }

    [Fact]
    public async Task Duration_mode_toggles_the_current_snapshot_without_changing_total_semantics()
    {
        AudioAsset card = Asset("Duration toggle track", 46);
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.FromResources("zh-Hans"),
            new Provider(session));
        viewModel.UpdateLibrarySelection(Details(card.Card), [card.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        player.PublishObservation(
            AudioPlaybackState.Paused,
            TimeSpan.FromSeconds(12.75),
            TimeSpan.FromSeconds(60));

        Assert.False(viewModel.IsShowingRemainingDuration);
        Assert.Equal("1:00", viewModel.DurationDisplayText);
        Assert.Equal("1:00", viewModel.DurationText);
        AudioSessionState before = session.GetState();
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        int seekCalls = player.SeekCalls;
        int stopCalls = player.StopCalls;

        viewModel.BeginPositionScrub();
        Assert.Equal(12.75, viewModel.PositionSeconds);
        viewModel.ToggleDurationDisplayMode();

        Assert.Equal("1:00", viewModel.DurationText);
        Assert.Equal(
            "剩余 0:48",
            viewModel.DurationDisplayText);
        Assert.True(viewModel.IsShowingRemainingDuration);
        Assert.Equal("切换曲目时长显示", viewModel.DurationModeAccessibleName);
        Assert.Contains("当前右端显示 剩余 0:48", viewModel.DurationModeHelpText);
        Assert.Contains("切换到总时长", viewModel.DurationModeHelpText);
        Assert.Equal(before.QueueRevision, session.GetState().QueueRevision);
        Assert.Equal(
            before.Queue.CurrentEntryId,
            session.GetState().Queue.CurrentEntryId);
        Assert.Equal(before.Position, session.GetState().Position);
        Assert.Equal(before.Duration, session.GetState().Duration);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(seekCalls, player.SeekCalls);
        Assert.Equal(stopCalls, player.StopCalls);
        viewModel.EndPositionScrub();

        viewModel.ToggleDurationDisplayMode();
        Assert.False(viewModel.IsShowingRemainingDuration);
        Assert.Equal("1:00", viewModel.DurationDisplayText);
        Assert.Equal("切换曲目时长显示", viewModel.DurationModeAccessibleName);
        Assert.Contains("当前右端显示总时长 1:00", viewModel.DurationModeHelpText);
        Assert.Contains("切换到剩余时间", viewModel.DurationModeHelpText);
    }

    [Fact]
    public async Task Remaining_time_uses_raw_ticks_and_recovers_from_unknown()
    {
        AudioAsset card = Asset("Remaining boundaries", 47);
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player,
            store: null,
            shuffleRandom: new Random(1));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.FromResources("zh-Hans"),
            new Provider(session));
        viewModel.UpdateLibrarySelection(Details(card.Card), [card.Card]);
        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        viewModel.ToggleDurationDisplayMode();

        TimeSpan duration = TimeSpan.FromSeconds(60.5);
        TimeSpan position = TimeSpan.FromSeconds(12.25);
        player.PublishObservation(
            AudioPlaybackState.Playing,
            position,
            duration);
        Assert.Equal("0:12", viewModel.PositionText);
        Assert.Equal("1:00", viewModel.DurationText);
        Assert.Equal("剩余 0:49", viewModel.DurationDisplayText);

        var displayNotifications = new List<string?>();
        var helpTextNotifications = new List<string?>();
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName
                == nameof(AudioPlayerViewModel.DurationDisplayText))
            {
                displayNotifications.Add(
                    viewModel.DurationDisplayText);
            }
            else if (args.PropertyName
                == nameof(AudioPlayerViewModel.DurationModeHelpText))
            {
                helpTextNotifications.Add(
                    viewModel.DurationModeHelpText);
            }
        };
        duration = TimeSpan.FromSeconds(60.75);
        position = TimeSpan.FromSeconds(12.75);
        player.PublishObservation(
            AudioPlaybackState.Playing,
            position,
            duration);
        Assert.Equal("剩余 0:48", viewModel.DurationDisplayText);
        player.PublishObservation(
            AudioPlaybackState.Playing,
            position,
            duration + TimeSpan.FromTicks(1));
        Assert.Equal("0:12", viewModel.PositionText);
        Assert.Equal("1:00", viewModel.DurationText);
        Assert.Equal("剩余 0:49", viewModel.DurationDisplayText);
        Assert.Contains("剩余 0:49", displayNotifications);
        Assert.Contains(
            helpTextNotifications,
            value => value?.Contains(
                "当前右端显示 剩余 0:49",
                StringComparison.Ordinal) == true);

        player.PublishObservation(
            AudioPlaybackState.Paused,
            TimeSpan.FromSeconds(59.75),
            TimeSpan.FromSeconds(60));
        Assert.Equal("剩余 0:01", viewModel.DurationDisplayText);

        player.PublishObservation(
            AudioPlaybackState.Paused,
            TimeSpan.FromSeconds(60),
            TimeSpan.FromSeconds(60));
        Assert.Equal("剩余 0:00", viewModel.DurationDisplayText);

        player.PublishObservation(
            AudioPlaybackState.Paused,
            position: null,
            duration: TimeSpan.FromSeconds(60));
        Assert.Equal("--:--", viewModel.DurationDisplayText);
        Assert.Contains(
            "当前右端显示 剩余 --:--",
            viewModel.DurationModeHelpText);
        Assert.Contains("切换到总时长", viewModel.DurationModeHelpText);
        player.PublishObservation(
            AudioPlaybackState.Paused,
            TimeSpan.FromSeconds(10),
            duration: null);
        Assert.Equal("--:--", viewModel.DurationDisplayText);
        player.PublishObservation(
            AudioPlaybackState.Paused,
            TimeSpan.FromSeconds(-1),
            TimeSpan.FromSeconds(60));
        Assert.Equal("--:--", viewModel.DurationDisplayText);
        player.PublishObservation(
            AudioPlaybackState.Paused,
            TimeSpan.FromSeconds(61),
            TimeSpan.FromSeconds(60));
        Assert.Equal("--:--", viewModel.DurationDisplayText);
        player.PublishObservation(
            AudioPlaybackState.Paused,
            TimeSpan.Zero,
            TimeSpan.Zero);
        Assert.Equal("--:--", viewModel.DurationDisplayText);

        player.PublishObservation(
            AudioPlaybackState.Paused,
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(60));
        Assert.Equal("剩余 0:50", viewModel.DurationDisplayText);

        player.PublishObservation(
            AudioPlaybackState.Paused,
            TimeSpan.Zero,
            TimeSpan.MaxValue);
        Assert.Equal(
            "256204778:48:05",
            viewModel.DurationText);
        Assert.Equal(
            "剩余 256204778:48:06",
            viewModel.DurationDisplayText);

        await session.SetQueueAsync(
            [],
            selectedEntryId: null,
            TestContext.Current.CancellationToken);
        await WaitUntilAsync(
            () => !viewModel.HasCurrentTrack,
            TestContext.Current.CancellationToken);
        Assert.Equal("--:--", viewModel.DurationDisplayText);
        Assert.Equal("0:00", viewModel.DurationText);
    }

    [Fact]
    public async Task Remaining_time_keeps_the_current_entry_and_rejects_late_playback()
    {
        AudioAsset sharedAsset = Asset("Same Horizon", 48);
        AudioQueueEntry first = new(
            Guid.NewGuid(),
            new AudioAssetReference(
                sharedAsset.Card.Id,
                sharedAsset.Card.MetadataVersion));
        AudioQueueEntry second = new(
            Guid.NewGuid(),
            new AudioAssetReference(
                sharedAsset.Card.Id,
                sharedAsset.Card.MetadataVersion));
        Assert.Equal(first.Asset.AssetId, second.Asset.AssetId);
        Assert.NotEqual(first.EntryId, second.EntryId);
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player,
            store: null,
            shuffleRandom: new Random(1));
        await session.SetQueueAsync(
            [first, second],
            first.EntryId,
            TestContext.Current.CancellationToken);
        await session.PlayAsync(TestContext.Current.CancellationToken);
        player.PublishObservation(
            AudioPlaybackState.Paused,
            TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(60));
        Guid firstPlaybackId = player.CurrentPlaybackId;
        Assert.NotEqual(Guid.Empty, firstPlaybackId);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.FromResources("en-US"),
            new Provider(session));
        await viewModel.InitializeAsync(
            TestContext.Current.CancellationToken);
        viewModel.ToggleDurationDisplayMode();
        Assert.Equal(
            first.EntryId,
            viewModel.CurrentEntryId);
        Assert.Equal(
            "Remaining 0:50",
            viewModel.DurationDisplayText);

        await session.SelectAsync(
            second.EntryId,
            play: true,
            TestContext.Current.CancellationToken);
        await WaitUntilAsync(
            () => viewModel.CurrentEntryId == second.EntryId
                && session.GetState().State
                    == AudioPlaybackState.Playing,
            TestContext.Current.CancellationToken);
        player.PublishObservation(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(20),
            TimeSpan.FromSeconds(65));
        Guid secondPlaybackId = player.CurrentPlaybackId;
        Assert.NotEqual(firstPlaybackId, secondPlaybackId);
        Assert.True(viewModel.IsShowingRemainingDuration);
        player.PublishObservation(
            AudioPlaybackState.Playing,
            position: null,
            duration: TimeSpan.FromSeconds(65));
        Assert.Equal("--:--", viewModel.PositionText);
        Assert.Equal("1:05", viewModel.DurationText);
        Assert.Equal("--:--", viewModel.DurationDisplayText);
        Assert.Contains(
            "Remaining --:--",
            viewModel.DurationModeHelpText);

        player.PublishObservationFor(
            firstPlaybackId,
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(55),
            TimeSpan.FromSeconds(120));
        await Task.Delay(25, TestContext.Current.CancellationToken);

        Assert.Equal(second.EntryId, viewModel.CurrentEntryId);
        Assert.Equal("--:--", viewModel.PositionText);
        Assert.Equal("1:05", viewModel.DurationText);
        Assert.Equal("--:--", viewModel.DurationDisplayText);

        await session.SetQueueAsync(
            [],
            selectedEntryId: null,
            TestContext.Current.CancellationToken);
        await WaitUntilAsync(
            () => !viewModel.HasCurrentTrack,
            TestContext.Current.CancellationToken);
        Assert.Equal("--:--", viewModel.DurationDisplayText);

        var fresh = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.FromResources("en-US"),
            new Provider(session));
        await fresh.InitializeAsync(
            TestContext.Current.CancellationToken);
        Assert.False(fresh.IsShowingRemainingDuration);
        Assert.Equal("0:00", fresh.DurationDisplayText);
    }

    [Fact]
    public async Task Transport_ticket_crosses_vm_gate_without_rebinding_after_reselection()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset cardA = Asset("Restored A", 11);
        AudioAsset cardB = Asset("Restored B", 12);
        AudioSpaceBinding binding = Binding();
        var entryA = new AudioQueueEntry(
            cardA.Card.Id,
            new AudioAssetReference(cardA.Card.Id, cardA.Card.MetadataVersion));
        var entryB = new AudioQueueEntry(
            cardB.Card.Id,
            new AudioAssetReference(cardB.Card.Id, cardB.Card.MetadataVersion));
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entryA, entryB],
            entryA.EntryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entryA.EntryId, entryB.EntryId]);
        var store = new StoredSession(binding, new(1, snapshot));
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(access, player, store);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(token);
        AudioTransportTicket oldTicket =
            Assert.IsType<AudioTransportTicket>(
                viewModel.CaptureTransportTicket());

        await viewModel.NextAsync(token);
        await viewModel.ExecuteTransportCommandAsync(
            oldTicket,
            new(AudioTransportCommand.Pause),
            token);

        Assert.Equal(entryB.EntryId, session.GetState().Queue.CurrentEntryId);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
        AudioTransportTicket currentTicket =
            Assert.IsType<AudioTransportTicket>(
                viewModel.CaptureTransportTicket());
        await viewModel.ExecuteTransportCommandAsync(
            currentTicket,
            new(AudioTransportCommand.Play),
            token);
        Assert.Equal(1, access.OpenCalls);
        Assert.Equal(1, player.PrepareCalls);
        Assert.Equal(1, player.PlayCalls);
    }

    [Fact]
    public async Task Controller_starts_after_first_playback_when_startup_was_not_ready()
    {
        var token = TestContext.Current.CancellationToken;
        IUiStringProvider strings =
            UiStringTestData.FromResources("zh-Hans");
        AudioAsset cardA = Asset("First track", 1);
        AudioAsset cardB = Asset("Second track", 2);
        var cards = new[] { cardA.Card, cardB.Card };
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player());
        await using (session)
        {
            var viewModel = new AudioPlayerViewModel(
                new ImmediateDispatcher(),
                strings,
                new Provider(session));
            var adapter = new RecordingSystemMediaTransportAdapter();
            var controller = new AudioTransportController(
                viewModel,
                adapter,
                () => (nint)42,
                new ImmediateDispatcher(),
                strings);

            Assert.False(await controller.StartAsync(token));
            Assert.Equal(0, adapter.InitializeCount);
            Assert.Equal(
                strings.Get(UiTextKey.AudioSystemControlsUnavailable),
                viewModel.StatusMessage);

            viewModel.UpdateLibrarySelection(Details(cardA.Card), cards);
            await viewModel.PlaySelectedCommand.ExecuteAsync(null);
            await WaitUntilAsync(
                () => adapter.InitializeCount == 1
                    && adapter.LastPublished is
                    {
                        Title: "First track",
                        State: AudioPlaybackState.Playing
                    },
                token);

            Assert.True(controller.IsStarted);
            Assert.Equal(1, adapter.InitializeCount);
            Assert.Equal(string.Empty, viewModel.StatusMessage);

            adapter.Raise(new(AudioTransportCommand.Pause));
            await WaitUntilAsync(
                () => session.GetState().State
                        == AudioPlaybackState.Paused
                    && adapter.LastPublished?.State
                        == AudioPlaybackState.Paused,
                token);

            adapter.Raise(new(AudioTransportCommand.Play));
            await WaitUntilAsync(
                () => session.GetState().State
                        == AudioPlaybackState.Playing
                    && adapter.LastPublished?.State
                        == AudioPlaybackState.Playing,
                token);

            adapter.Raise(new(AudioTransportCommand.Next));
            await WaitUntilAsync(
                () => session.GetState().Queue.CurrentEntryId
                        == cardB.Card.Id
                    && adapter.LastPublished is
                    {
                        Title: "Second track",
                        State: AudioPlaybackState.Playing
                    },
                token);

            Assert.Equal(1, adapter.InitializeCount);
            Assert.Null(await controller.CloseForShutdownAsync(token));
            Assert.Equal(1, adapter.DisposeCount);
        }
    }

    [Fact]
    public async Task Command_before_startup_initialization_keeps_the_user_action()
    {
        var token = TestContext.Current.CancellationToken;
        AudioAsset restored = Asset("Saved track", 6);
        AudioAsset selected = Asset("Selected track", 7);
        AudioSpaceBinding binding = Binding();
        var savedEntry = new AudioQueueEntry(
            restored.Card.Id,
            new AudioAssetReference(
                restored.Card.Id,
                restored.Card.MetadataVersion));
        AudioPersistentSnapshot saved = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [savedEntry],
            savedEntry.EntryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [savedEntry.EntryId]);
        var store = new StoredSession(binding, new(1, saved));
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(access, player, store);
        var provider = new Provider(session);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            provider);
        viewModel.UpdateLibrarySelection(
            Details(selected.Card),
            [selected.Card]);

        await viewModel.PlaySelectedCommand.ExecuteAsync(null);
        await viewModel.InitializeAsync(token);

        AudioSessionState state = session.GetState();
        Assert.Equal(AudioPlaybackState.Playing, state.State);
        Assert.Equal(selected.Card.Id, state.Queue.CurrentEntryId);
        Assert.Single(state.Queue.Entries);
        Assert.Equal(selected.Card.Id, state.Queue.Entries[0].EntryId);
        Assert.Equal(1, provider.GetCalls);
        Assert.Equal(1, store.LoadCalls);
        Assert.Equal(1, player.PlayCalls);
        Assert.True(viewModel.GetTransportPresentation().IsReady);
        Assert.NotNull(viewModel.CaptureTransportTicket());
        viewModel.SealTransportPresentation();
        Assert.Null(viewModel.CaptureTransportTicket());
        Assert.False(viewModel.GetTransportPresentation().IsReady);
        await viewModel.DrainTransportPresentationAsync(token);
    }

    [Fact]
    public async Task Startup_initialization_does_not_report_failure_during_close()
    {
        var token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding();
        var store = new BlockingStoredSession(binding);
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(access, player, store);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));

        Task initialization = viewModel.InitializeAsync(token);
        await store.LoadStarted.Task.WaitAsync(token);
        Task close = session.CloseAsync(token);
        await Task.WhenAll(initialization, close).WaitAsync(token);

        Assert.True(session.GetState().IsClosed);
        Assert.False(viewModel.IsBusy);
        Assert.NotEqual(
            AudioPersistenceStatus.Failed,
            session.GetState().Persistence);
        Assert.Equal(string.Empty, viewModel.StatusMessage);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);

        var persistenceStore = new DeferredFaultingStoredSession(
            binding,
            new AudioException(AudioErrorCode.PersistenceFailed));
        var persistenceAccess = new Access(binding);
        var persistencePlayer = new Player();
        var persistenceSession = new AudioPlaybackSession(
            persistenceAccess,
            persistencePlayer,
            persistenceStore);
        var persistenceViewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(persistenceSession));
        Task persistenceInitialization =
            persistenceViewModel.InitializeAsync(token);
        await persistenceStore.Started.Task.WaitAsync(token);
        Task persistenceClose = persistenceSession.CloseAsync(token);
        persistenceStore.Fail();
        await Task.WhenAll(
                persistenceInitialization,
                persistenceClose)
            .WaitAsync(token);
        Assert.True(persistenceSession.GetState().IsClosed);
        Assert.Equal(
            AudioPersistenceStatus.Failed,
            persistenceSession.GetState().Persistence);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioPersistenceFailed),
            persistenceViewModel.StatusMessage);
        Assert.Equal(0, persistenceAccess.OpenCalls);
        Assert.Equal(0, persistencePlayer.PrepareCalls);
        Assert.Equal(0, persistencePlayer.PlayCalls);

        var releaseUnknownProvider = new DeferredFailureProvider(
            new AudioException(AudioErrorCode.ReleaseUnknown));
        var releaseUnknownViewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            releaseUnknownProvider);
        using var releaseUnknownCancellation = new CancellationTokenSource();
        Task releaseUnknownInitialization =
            releaseUnknownViewModel.InitializeAsync(
                releaseUnknownCancellation.Token);
        await releaseUnknownProvider.Started.Task.WaitAsync(token);
        releaseUnknownCancellation.Cancel();
        releaseUnknownProvider.Fail();
        await releaseUnknownInitialization.WaitAsync(token);
        Assert.Equal(
            UiStringTestData.Library().Get(UiTextKey.AudioReleaseUnknown),
            releaseUnknownViewModel.StatusMessage);

        var closedProvider = new DeferredFailureProvider(
            new AudioException(AudioErrorCode.Closed));
        var closedViewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            closedProvider);
        using var closedCancellation = new CancellationTokenSource();
        Task closedInitialization = closedViewModel.InitializeAsync(
            closedCancellation.Token);
        await closedProvider.Started.Task.WaitAsync(token);
        closedCancellation.Cancel();
        closedProvider.Fail();
        await closedInitialization.WaitAsync(token);
        Assert.Equal(string.Empty, closedViewModel.StatusMessage);
    }

    [Fact]
    public async Task Startup_store_cancellation_without_caller_cancellation_is_persistence_failure()
    {
        var token = TestContext.Current.CancellationToken;
        AudioSpaceBinding binding = Binding();
        var store = new DeferredFaultingStoredSession(
            binding,
            new OperationCanceledException("Synthetic store timeout."));
        var access = new Access(binding);
        var player = new Player();
        var session = new AudioPlaybackSession(access, player, store);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));

        Task initialization = viewModel.InitializeAsync(token);
        await store.Started.Task.WaitAsync(token);
        store.Fail();
        await initialization.WaitAsync(token);

        Assert.False(token.IsCancellationRequested);
        Assert.False(session.GetState().IsClosed);
        Assert.Equal(
            AudioPersistenceStatus.Failed,
            session.GetState().Persistence);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioPersistenceFailed),
            viewModel.StatusMessage);
        Assert.Equal(0, access.OpenCalls);
        Assert.Equal(0, player.PrepareCalls);
        Assert.Equal(0, player.PlayCalls);
    }

    [Fact]
    public async Task Paused_current_track_exposes_a_stable_library_target_without_transport_change()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            Player player,
            Guid currentEntry,
            _,
            Guid currentAsset,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        player.PublishObservation(
            AudioPlaybackState.Paused,
            TimeSpan.FromSeconds(37),
            TimeSpan.FromMinutes(1));
        await WaitUntilAsync(
            () => viewModel.PositionSeconds == 37,
            token);

        Assert.True(viewModel.CanShowCurrentTrackInLibrary);
        Assert.True(
            viewModel.TryBeginCurrentTrackLibraryNavigation(
                out AudioLibraryNavigationRequest? request));
        Assert.NotNull(request);
        Assert.Equal(currentEntry, request.EntryId);
        Assert.Equal(currentAsset, request.AssetId);
        AudioSessionState before = session.GetState();
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;

        Assert.True(viewModel.ReportCurrentTrackLibraryNavigation(
            request,
            new SearchNavigationResult(
                SearchNavigationOutcome.Opened)));

        AudioSessionState after = session.GetState();
        Assert.Equal(before.Queue.CurrentEntryId, after.Queue.CurrentEntryId);
        Assert.Equal(before.Queue.Entries, after.Queue.Entries);
        Assert.Equal(AudioPlaybackState.Paused, after.State);
        Assert.Equal(TimeSpan.FromSeconds(37), after.Position);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioCurrentTrackShownInLibrary),
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Noncurrent_queue_entry_opens_its_exact_asset_without_switching_current()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            Player player,
            Guid firstEntry,
            Guid secondEntry,
            Guid firstAsset,
            Guid secondAsset) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        AudioQueueRow beta = viewModel.QueueRows.Single(
            row => row.EntryId == secondEntry);
        Assert.Equal(secondAsset, beta.AssetId);
        AudioSessionState before = session.GetState();
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        Assert.True(viewModel.TryBeginQueueEntryLibraryNavigation(
            beta,
            out AudioLibraryNavigationRequest? request));
        Assert.NotNull(request);
        Assert.False(request.RequiresCurrentEntry);
        Assert.Equal(session.Binding, request.Binding);
        var shell = new ShellViewModel(new ReadyStartupCoordinator());
        var navigation = new GatedLibraryNavigationAdapter(shell);
        var coordinator = new AudioLibraryNavigationCoordinator(
            shell,
            navigation);

        Task<SearchNavigationResult> opening = coordinator.OpenAsync(
            viewModel,
            request);
        await navigation.Started.Task.WaitAsync(token);
        navigation.Release.TrySetResult();
        SearchNavigationResult result = await opening.WaitAsync(token);

        AudioSessionState after = session.GetState();
        Assert.Equal(SearchNavigationOutcome.Opened, result.Outcome);
        Assert.Equal(secondAsset, navigation.SelectedAssetId);
        Assert.Equal(firstEntry, after.Queue.CurrentEntryId);
        Assert.Equal(firstAsset, after.Source?.AssetId);
        Assert.Equal(before.Queue.Entries, after.Queue.Entries);
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(AudioPlaybackState.Paused, after.State);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioQueueEntryShownInLibrary),
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Queue_entry_navigation_rejects_foreign_rows_and_queue_changes()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel firstViewModel,
            AudioPlaybackSession firstSession,
            _,
            _,
            Guid firstTargetEntry,
            _,
            _) = await CurrentPausedPairAsync(token);
        (
            AudioPlayerViewModel secondViewModel,
            AudioPlaybackSession secondSession,
            _,
            _,
            _,
            _,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession firstLifetime = firstSession;
        await using AudioPlaybackSession secondLifetime = secondSession;
        AudioQueueRow foreignRow = firstViewModel.QueueRows.Single(
            row => row.EntryId == firstTargetEntry);

        Assert.True(
            firstViewModel.TryBeginQueueEntryLibraryNavigation(
                foreignRow,
                out AudioLibraryNavigationRequest? firstRequest));
        Assert.NotNull(firstRequest);
        Assert.True(firstViewModel.ReportAudioLibraryNavigation(
            firstRequest,
            new SearchNavigationResult(
                SearchNavigationOutcome.Superseded)));
        Assert.False(
            secondViewModel.TryBeginQueueEntryLibraryNavigation(
                foreignRow,
                out _));

        AudioQueueRow targetRow = firstViewModel.QueueRows[1];
        Assert.True(
            firstViewModel.TryBeginQueueEntryLibraryNavigation(
                targetRow,
                out AudioLibraryNavigationRequest? request));
        Assert.NotNull(request);
        var shell = new ShellViewModel(new ReadyStartupCoordinator());
        var navigation = new GatedLibraryNavigationAdapter(shell);
        var coordinator = new AudioLibraryNavigationCoordinator(
            shell,
            navigation);
        Task<SearchNavigationResult> opening = coordinator.OpenAsync(
            firstViewModel,
            request);
        await navigation.Started.Task.WaitAsync(token);
        await firstSession.MoveQueueEntryToBoundaryAsync(
            request.EntryId,
            AudioQueueBoundary.Start,
            request.QueueRevision,
            token);
        navigation.Release.TrySetResult();
        SearchNavigationResult result = await opening.WaitAsync(token);

        Assert.Equal(SearchNavigationOutcome.Superseded, result.Outcome);
        Assert.Null(navigation.SelectedAssetId);
    }

    [Fact]
    public async Task Rebuilt_queue_rows_reject_the_old_instance_but_accept_the_current_instance()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            _,
            _,
            Guid secondEntry,
            _,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        AudioQueueRow staleRow = viewModel.QueueRows.Single(
            row => row.EntryId == secondEntry);

        await session.MoveQueueEntryToBoundaryAsync(
            secondEntry,
            AudioQueueBoundary.Start,
            session.GetState().QueueRevision,
            token);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count > 0
                && !viewModel.QueueRows.Any(row =>
                    ReferenceEquals(row, staleRow)),
            token);

        Assert.False(
            viewModel.TryBeginQueueEntryLibraryNavigation(
                staleRow,
                out _));
        AudioQueueRow currentRow = viewModel.QueueRows.Single(
            row => row.EntryId == secondEntry);
        Assert.True(
            viewModel.TryBeginQueueEntryLibraryNavigation(
                currentRow,
                out AudioLibraryNavigationRequest? request));
        Assert.NotNull(request);
    }

    [Fact]
    public async Task Stale_queue_navigation_is_not_sent_and_cleans_up_for_the_next_request()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            _,
            _,
            Guid noncurrentEntry,
            Guid currentAsset,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        var shell = new ShellViewModel(new ReadyStartupCoordinator());
        var navigation = new GatedLibraryNavigationAdapter(shell);
        var coordinator = new AudioLibraryNavigationCoordinator(
            shell,
            navigation);
        AudioQueueRow target = viewModel.QueueRows.Single(
            row => row.EntryId == noncurrentEntry);
        Assert.True(viewModel.TryBeginQueueEntryLibraryNavigation(
            target,
            out AudioLibraryNavigationRequest? staleRequest));
        Assert.NotNull(staleRequest);
        await viewModel.RemoveQueueEntryAsync(noncurrentEntry, token);

        SearchNavigationResult staleResult =
            await coordinator.OpenAsync(viewModel, staleRequest)
                .WaitAsync(token);

        Assert.Equal(SearchNavigationOutcome.Superseded, staleResult.Outcome);
        Assert.False(navigation.Started.Task.IsCompleted);
        Assert.Equal(0, navigation.OpenCalls);
        Assert.True(
            viewModel.TryBeginCurrentTrackLibraryNavigation(
                out AudioLibraryNavigationRequest? currentRequest));
        Assert.NotNull(currentRequest);
        Task<SearchNavigationResult> opening = coordinator.OpenAsync(
            viewModel,
            currentRequest);
        await navigation.Started.Task.WaitAsync(token);
        navigation.Release.TrySetResult();
        SearchNavigationResult opened = await opening.WaitAsync(token);

        Assert.Equal(SearchNavigationOutcome.Opened, opened.Outcome);
        Assert.Equal(currentAsset, navigation.SelectedAssetId);
        Assert.Equal(1, navigation.OpenCalls);
    }

    [Fact]
    public async Task A_stale_older_open_cannot_cancel_the_current_navigation()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            _,
            Guid firstEntry,
            Guid secondEntry,
            Guid firstAsset,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        var shell = new ShellViewModel(new ReadyStartupCoordinator());
        var navigation = new GatedLibraryNavigationAdapter(shell);
        var coordinator = new AudioLibraryNavigationCoordinator(
            shell,
            navigation);
        Assert.True(
            viewModel.TryBeginCurrentTrackLibraryNavigation(
                out AudioLibraryNavigationRequest? request));
        Assert.NotNull(request);
        Task<SearchNavigationResult> active = coordinator.OpenAsync(
            viewModel,
            request);
        await navigation.Started.Task.WaitAsync(token);
        AudioLibraryNavigationRequest older =
            request with
            {
                EntryId = secondEntry,
                AssetId = firstAsset,
                RequestVersion = request.RequestVersion - 1
            };

        SearchNavigationResult stale =
            await coordinator.OpenAsync(viewModel, older)
                .WaitAsync(token);

        Assert.Equal(SearchNavigationOutcome.Superseded, stale.Outcome);
        Assert.Equal(1, navigation.OpenCalls);
        Assert.False(active.IsCompleted);
        navigation.Release.TrySetResult();
        SearchNavigationResult opened = await active.WaitAsync(token);
        Assert.Equal(SearchNavigationOutcome.Opened, opened.Outcome);
        Assert.Equal(firstAsset, navigation.SelectedAssetId);
        Assert.Equal(firstEntry, viewModel.CurrentEntryId);
    }

    [Fact]
    public async Task Volume_and_mute_are_independent_and_do_not_change_the_current_queue()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            Player player,
            Guid currentEntry,
            _,
            Guid currentAsset,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        AudioSessionState before = session.GetState();
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;

        Assert.True(await viewModel.SetVolumePercentAsync(0, token));
        Assert.Equal(0, session.GetState().Volume);
        Assert.False(session.GetState().IsMuted);
        Assert.True(await viewModel.SetMutedAsync(true, token));
        Assert.Equal(0, session.GetState().Volume);
        Assert.True(session.GetState().IsMuted);
        Assert.True(await viewModel.SetVolumePercentAsync(35, token));
        Assert.Equal(0.35, session.GetState().Volume);
        Assert.True(session.GetState().IsMuted);
        Assert.True(await viewModel.SetMutedAsync(false, token));
        Assert.Equal(0.35, session.GetState().Volume);
        Assert.False(session.GetState().IsMuted);

        AudioSessionState after = session.GetState();
        Assert.Equal(currentEntry, after.Queue.CurrentEntryId);
        Assert.Equal(currentAsset, after.Source?.AssetId);
        Assert.Equal(before.Queue.Entries, after.Queue.Entries);
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(AudioPlaybackState.Paused, after.State);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
    }

    [Fact]
    public async Task Queued_volume_and_mute_intents_merge_the_latest_other_field()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            Player player,
            _,
            _,
            _,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        var firstVolumeStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstVolume = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        player.VolumeHook = async (volume, muted, cancellationToken) =>
        {
            int call = Interlocked.Increment(ref calls);
            if (call == 1)
            {
                firstVolumeStarted.TrySetResult();
                await releaseFirstVolume.Task.WaitAsync(cancellationToken);
            }
            return new AudioPlaybackSettings(volume, muted);
        };

        Task<bool> first = viewModel.SetVolumePercentAsync(40, token);
        await firstVolumeStarted.Task.WaitAsync(token);
        Task<bool> second = viewModel.SetMutedAsync(true, token);
        releaseFirstVolume.TrySetResult();

        Assert.True(await first.WaitAsync(token));
        Assert.True(await second.WaitAsync(token));
        Assert.Equal(0.4, session.GetState().Volume);
        Assert.True(session.GetState().IsMuted);
        Assert.Equal(
            new AudioPlaybackSettings(0.4, true),
            player.VolumeRequests[^1]);
    }

    [Fact]
    public async Task Pending_mute_does_not_get_undone_by_a_later_volume_intent()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            Player player,
            _,
            _,
            _,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        var muteStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseMute = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        player.VolumeHook = async (volume, muted, cancellationToken) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                muteStarted.TrySetResult();
                await releaseMute.Task.WaitAsync(cancellationToken);
            }
            return new AudioPlaybackSettings(volume, muted);
        };

        Task<bool> muting = viewModel.SetMutedAsync(true, token);
        await muteStarted.Task.WaitAsync(token);
        Task<bool> volume = viewModel.SetVolumePercentAsync(25, token);
        releaseMute.TrySetResult();

        Assert.True(await muting.WaitAsync(token));
        Assert.True(await volume.WaitAsync(token));
        Assert.Equal(0.25, session.GetState().Volume);
        Assert.True(session.GetState().IsMuted);
        Assert.Equal(
            new AudioPlaybackSettings(0.25, true),
            player.VolumeRequests[^1]);
    }

    [Fact]
    public async Task Failed_volume_request_can_retry_without_claiming_success()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            Player player,
            _,
            _,
            _,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        bool fail = true;
        player.VolumeHook = (volume, muted, cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (fail)
                return Task.FromException<AudioPlaybackSettings>(
                    new AudioException(AudioErrorCode.PlaybackFailed));
            return Task.FromResult(
                new AudioPlaybackSettings(volume, muted));
        };

        Assert.False(await viewModel.SetMutedAsync(true, token));
        Assert.False(session.GetState().IsMuted);
        Assert.Contains(
            "无法更改播放器音量",
            viewModel.StatusMessage,
            StringComparison.Ordinal);

        fail = false;
        Assert.True(await viewModel.SetMutedAsync(true, token));
        Assert.True(session.GetState().IsMuted);
    }

    [Fact]
    public async Task Playback_rate_uses_the_displayed_ticket_and_preserves_transport()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            Player player,
            Guid currentEntry,
            _,
            Guid currentAsset,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        await PreparePlaybackRateAsync(
            viewModel,
            session,
            token);
        AudioSessionState before = session.GetState();
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        int seekCalls = player.SeekCalls;

        Assert.True(viewModel.CanAdjustPlaybackRate);
        Assert.Equal("1×", viewModel.PlaybackRateButtonLabel);
        Assert.True(
            await viewModel.SetPlaybackRateAsync(
                1.25,
                token));

        AudioSessionState after = session.GetState();
        Assert.Equal(1.25, viewModel.PlaybackRate);
        Assert.Equal("1.25×", viewModel.PlaybackRateButtonLabel);
        Assert.Contains(
            "1.25×",
            viewModel.PlaybackRateAccessibleName,
            StringComparison.Ordinal);
        Assert.Equal(1.25, after.PlaybackRate);
        Assert.Equal(currentEntry, after.Queue.CurrentEntryId);
        Assert.Equal(currentAsset, after.Source?.AssetId);
        Assert.Equal(before.QueueRevision, after.QueueRevision);
        Assert.Equal(before.Queue.Entries, after.Queue.Entries);
        Assert.Equal(before.State, after.State);
        Assert.Equal(before.Position, after.Position);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(seekCalls, player.SeekCalls);
        Assert.Equal(1, player.PlaybackRateCalls);
    }

    [Fact]
    public async Task Failed_playback_rate_request_keeps_confirmed_value_and_can_retry()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            Player player,
            _,
            _,
            _,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        await PreparePlaybackRateAsync(
            viewModel,
            session,
            token);
        int playCalls = player.PlayCalls;
        int seekCalls = player.SeekCalls;
        bool fail = true;
        player.PlaybackRateHook =
            (_, rate, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (fail)
                {
                    return Task.FromException<
                        AudioPlaybackRateSettings>(
                        new AudioException(
                            AudioErrorCode.PlaybackFailed));
                }
                player.PlaybackRate = rate;
                return Task.FromResult(
                    new AudioPlaybackRateSettings(rate));
            };

        Assert.False(
            await viewModel.SetPlaybackRateAsync(
                1.5,
                token));
        Assert.Equal(1.0, viewModel.PlaybackRate);
        Assert.Equal(1.0, session.GetState().PlaybackRate);
        Assert.Contains(
            "无法应用所选播放速度",
            viewModel.StatusMessage,
            StringComparison.Ordinal);

        fail = false;
        Assert.True(
            await viewModel.SetPlaybackRateAsync(
                1.5,
                token));
        Assert.Equal(1.5, viewModel.PlaybackRate);
        Assert.Equal(1.5, session.GetState().PlaybackRate);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.Equal(seekCalls, player.SeekCalls);
    }

    [Fact]
    public async Task Unknown_playback_rate_is_shown_as_unknown_and_can_recover()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            Player player,
            _,
            _,
            _,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        await PreparePlaybackRateAsync(
            viewModel,
            session,
            token);
        bool fail = true;
        player.PlaybackRateHook =
            (_, rate, _) =>
            {
                if (fail)
                {
                    var failure = new InvalidOperationException(
                        "fixture.rate_unknown");
                    failure.Data[
                        "audio.playback_rate.safety_unknown"] =
                        true;
                    return Task.FromException<
                        AudioPlaybackRateSettings>(
                        failure);
                }
                player.PlaybackRate = rate;
                return Task.FromResult(
                    new AudioPlaybackRateSettings(rate));
            };

        Assert.False(
            await viewModel.SetPlaybackRateAsync(
                1.25,
                token));
        Assert.False(viewModel.IsPlaybackRateKnown);
        Assert.Equal("?", viewModel.PlaybackRateButtonLabel);
        Assert.Null(session.GetState().PlaybackRate);

        fail = false;
        Assert.True(
            await viewModel.SetPlaybackRateAsync(
                1.25,
                token));
        Assert.True(viewModel.IsPlaybackRateKnown);
        Assert.Equal("1.25×", viewModel.PlaybackRateButtonLabel);
        Assert.Equal(1.25, session.GetState().PlaybackRate);
    }

    [Fact]
    public async Task Playback_rate_is_unavailable_before_the_source_is_prepared()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioAsset asset = Asset("Unprepared rate", 43);
        Guid entryId = Guid.NewGuid();
        var player = new Player();
        AudioPlaybackSession session = new(
            new Access(Binding()),
            player);
        await using AudioPlaybackSession sessionLifetime = session;
        await session.SetQueueAsync(
            [
                new AudioQueueEntry(
                    entryId,
                    new AudioAssetReference(
                        asset.Card.Id,
                        asset.Card.MetadataVersion))
            ],
            entryId,
            token);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => viewModel.CurrentEntryId == entryId,
            token);
        long queueRevision =
            session.GetState().QueueRevision;

        Assert.False(viewModel.CanAdjustPlaybackRate);
        Assert.Contains(
            "尚未准备",
            viewModel.PlaybackRateHelpText,
            StringComparison.Ordinal);
        Assert.False(
            await viewModel.SetPlaybackRateAsync(
                1.25,
                token));
        Assert.Equal(0, player.PlaybackRateCalls);
        Assert.Equal(0, player.PlayCalls);
        Assert.Equal(
            queueRevision,
            session.GetState().QueueRevision);
    }

    [Fact]
    public async Task Playback_rate_keeps_the_latest_queued_intent()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            Player player,
            _,
            _,
            _,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        await PreparePlaybackRateAsync(
            viewModel,
            session,
            token);
        var firstStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        player.PlaybackRateHook =
            async (_, rate, cancellationToken) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    firstStarted.TrySetResult();
                    await releaseFirst.Task.WaitAsync(
                        cancellationToken);
                }
                player.PlaybackRate = rate;
                return new AudioPlaybackRateSettings(rate);
            };

        Task<bool>? first = null;
        Task<bool>? second = null;
        try
        {
            first = viewModel.SetPlaybackRateAsync(1.5, token);
            await firstStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                token);
            second = viewModel.SetPlaybackRateAsync(2.0, token);
        }
        finally
        {
            releaseFirst.TrySetResult();
        }

        Assert.False(await first!.WaitAsync(
            TimeSpan.FromSeconds(5),
            token));
        Assert.True(await second!.WaitAsync(
            TimeSpan.FromSeconds(5),
            token));
        Assert.Equal(2.0, session.GetState().PlaybackRate);
        Assert.Equal("2×", viewModel.PlaybackRateButtonLabel);
        Assert.Equal(
            [1.5, 2.0],
            player.PlaybackRateRequests);
    }

    [Fact]
    public async Task Sealed_transport_cannot_change_playback_rate()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            Player player,
            _,
            _,
            _,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        await PreparePlaybackRateAsync(
            viewModel,
            session,
            token);
        viewModel.SealTransportPresentation();

        Assert.False(viewModel.CanAdjustPlaybackRate);
        Assert.False(
            await viewModel.SetPlaybackRateAsync(2.0, token));
        Assert.Equal(0, player.PlaybackRateCalls);
        Assert.Equal(1.0, session.GetState().PlaybackRate);
    }

    [Fact]
    public async Task Changing_track_during_library_open_cancels_before_selection()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            _,
            Guid firstEntry,
            Guid secondEntry,
            Guid firstAsset,
            Guid secondAsset) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        var shell = new ShellViewModel(new ReadyStartupCoordinator());
        var navigation = new GatedLibraryNavigationAdapter(shell);
        var coordinator = new AudioLibraryNavigationCoordinator(
            shell,
            navigation);
        Assert.True(
            viewModel.TryBeginCurrentTrackLibraryNavigation(
                out AudioLibraryNavigationRequest? request));
        Assert.NotNull(request);
        Assert.Equal(firstEntry, request.EntryId);
        Assert.Equal(firstAsset, request.AssetId);

        Task<SearchNavigationResult> opening = coordinator.OpenAsync(
            viewModel,
            request);
        await navigation.Started.Task.WaitAsync(token);
        await session.SetQueueAsync(
            session.GetState().Queue.Entries,
            secondEntry,
            token);
        await WaitUntilAsync(
            () => viewModel.CurrentEntryId == secondEntry,
            token);
        navigation.Release.TrySetResult();
        SearchNavigationResult result = await opening.WaitAsync(token);

        Assert.Equal(SearchNavigationOutcome.Superseded, result.Outcome);
        Assert.Null(navigation.SelectedAssetId);
        Assert.Equal("inbox", shell.SelectedPageKey);
        Assert.Equal(secondEntry, viewModel.CurrentEntryId);
        Assert.Equal(secondAsset, viewModel.CurrentAssetId);
        Assert.DoesNotContain(
            "selected in the formal library",
            viewModel.StatusMessage,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Current_paused_track_opens_its_exact_asset_when_navigation_is_current()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            _,
            Guid firstEntry,
            _,
            Guid firstAsset,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        var shell = new ShellViewModel(new ReadyStartupCoordinator());
        var navigation = new GatedLibraryNavigationAdapter(shell);
        var coordinator = new AudioLibraryNavigationCoordinator(
            shell,
            navigation);
        Assert.True(
            viewModel.TryBeginCurrentTrackLibraryNavigation(
                out AudioLibraryNavigationRequest? request));
        Assert.NotNull(request);
        Task<SearchNavigationResult> opening = coordinator.OpenAsync(
            viewModel,
            request);
        await navigation.Started.Task.WaitAsync(token);
        navigation.Release.TrySetResult();
        SearchNavigationResult result = await opening.WaitAsync(token);

        Assert.Equal(SearchNavigationOutcome.Opened, result.Outcome);
        Assert.Equal(firstAsset, navigation.SelectedAssetId);
        Assert.Equal("library", shell.SelectedPageKey);
        Assert.Equal(firstEntry, viewModel.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, session.GetState().State);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioCurrentTrackShownInLibrary),
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Later_shell_navigation_cancels_blocked_library_open()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        (
            AudioPlayerViewModel viewModel,
            AudioPlaybackSession session,
            _,
            Guid firstEntry,
            _,
            Guid firstAsset,
            _) = await CurrentPausedPairAsync(token);
        await using AudioPlaybackSession sessionLifetime = session;
        var shell = new ShellViewModel(new ReadyStartupCoordinator());
        var navigation = new GatedLibraryNavigationAdapter(shell);
        var coordinator = new AudioLibraryNavigationCoordinator(
            shell,
            navigation);
        Assert.True(
            viewModel.TryBeginCurrentTrackLibraryNavigation(
                out AudioLibraryNavigationRequest? request));
        Assert.NotNull(request);
        Task<SearchNavigationResult> opening = coordinator.OpenAsync(
            viewModel,
            request);
        await navigation.Started.Task.WaitAsync(token);
        Assert.Equal(firstEntry, request.EntryId);
        Assert.Equal(firstAsset, request.AssetId);

        shell.InvalidatePageNavigation();
        navigation.Release.TrySetResult();
        SearchNavigationResult result = await opening.WaitAsync(token);

        Assert.Equal(SearchNavigationOutcome.Superseded, result.Outcome);
        Assert.Null(navigation.SelectedAssetId);
        Assert.Equal("inbox", shell.SelectedPageKey);
        Assert.Equal(firstEntry, viewModel.CurrentEntryId);
    }

    [Fact]
    public async Task Queue_durations_preserve_duplicate_entries_and_round_the_exact_total()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioAsset repeated = Asset("Repeated duration", 370);
        AudioAsset shortTrack = Asset("Short duration", 371);
        AudioAsset unknown = Asset("Unknown duration", 372);
        Guid firstRepeatedEntry = Guid.NewGuid();
        Guid secondRepeatedEntry = Guid.NewGuid();
        Guid shortEntry = Guid.NewGuid();
        Guid unknownEntry = Guid.NewGuid();
        AudioQueueEntry[] entries =
        [
            new(
                firstRepeatedEntry,
                new AudioAssetReference(
                    repeated.Card.Id,
                    repeated.Card.MetadataVersion)),
            new(
                shortEntry,
                new AudioAssetReference(
                    shortTrack.Card.Id,
                    shortTrack.Card.MetadataVersion)),
            new(
                secondRepeatedEntry,
                new AudioAssetReference(
                    repeated.Card.Id,
                    repeated.Card.MetadataVersion)),
            new(
                unknownEntry,
                new AudioAssetReference(
                    unknown.Card.Id,
                    unknown.Card.MetadataVersion))
        ];
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player);
        await using AudioPlaybackSession sessionLifetime = session;
        await session.SetQueueAsync(
            entries,
            firstRepeatedEntry,
            token);
        var query = new QueueMetadataQuery(
        [
            Metadata(
                repeated.Card,
                "Duration Artist",
                duration: TimeSpan.FromMilliseconds(700)),
            Metadata(
                shortTrack.Card,
                "Duration Artist",
                duration: TimeSpan.FromMilliseconds(59_800)),
            Metadata(unknown.Card, "Duration Artist")
        ]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        viewModel.UpdateLibraryBrowseWindow([], null);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 4
                && viewModel.QueueRows.All(row =>
                    row.QueueMetadataResolved)
                && viewModel.QueueDurationSummary
                    == "已知时长合计：1:01；另有 1 首时长未知。",
            token);

        Assert.Equal(
            "0:00",
            viewModel.QueueRows.Single(row =>
                row.EntryId == firstRepeatedEntry).DurationText);
        Assert.Equal(
            "0:00",
            viewModel.QueueRows.Single(row =>
                row.EntryId == secondRepeatedEntry).DurationText);
        Assert.Equal(
            "0:59",
            viewModel.QueueRows.Single(row =>
                row.EntryId == shortEntry).DurationText);
        Assert.Equal(
            "--:--",
            viewModel.QueueRows.Single(row =>
                row.EntryId == unknownEntry).DurationText);

        AudioSessionState before = session.GetState();
        int prepareCalls = player.PrepareCalls;
        int playCalls = player.PlayCalls;
        await viewModel.RemoveQueueEntryAsync(
            secondRepeatedEntry,
            token);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 3
                && viewModel.QueueDurationSummary
                    == "已知时长合计：1:00；另有 1 首时长未知。",
            token);

        AudioSessionState removed = session.GetState();
        Assert.Equal(
            firstRepeatedEntry,
            removed.Queue.CurrentEntryId);
        Assert.Equal(before.State, removed.State);
        Assert.Equal(before.Position, removed.Position);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
        Assert.True(viewModel.CanUndoQueueEntryRemoval);

        await viewModel.UndoQueueEntryRemovalCommand
            .ExecuteAsync(null);

        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 4
                && viewModel.QueueDurationSummary
                    == "已知时长合计：1:01；另有 1 首时长未知。",
            token);
        Assert.Equal(
            [
                firstRepeatedEntry,
                shortEntry,
                secondRepeatedEntry,
                unknownEntry
            ],
            viewModel.QueueRows.Select(row => row.EntryId));
        AudioSessionState restored = session.GetState();
        Assert.Equal(
            firstRepeatedEntry,
            restored.Queue.CurrentEntryId);
        Assert.Equal(before.State, restored.State);
        Assert.Equal(before.Position, restored.Position);
        Assert.Equal(prepareCalls, player.PrepareCalls);
        Assert.Equal(playCalls, player.PlayCalls);
    }

    [Fact]
    public async Task Queue_duration_total_uses_int128_and_handles_maximum_timespans()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioAsset maximum = Asset("Maximum duration", 373);
        AudioAsset fraction = Asset("Fractional duration", 374);
        Guid maximumFirst = Guid.NewGuid();
        Guid maximumSecond = Guid.NewGuid();
        Guid fractionalEntry = Guid.NewGuid();
        AudioQueueEntry[] entries =
        [
            new(
                maximumFirst,
                new AudioAssetReference(
                    maximum.Card.Id,
                    maximum.Card.MetadataVersion)),
            new(
                maximumSecond,
                new AudioAssetReference(
                    maximum.Card.Id,
                    maximum.Card.MetadataVersion)),
            new(
                fractionalEntry,
                new AudioAssetReference(
                    fraction.Card.Id,
                    fraction.Card.MetadataVersion))
        ];
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player());
        await using AudioPlaybackSession sessionLifetime = session;
        await session.SetQueueAsync(
            entries,
            maximumFirst,
            token);
        var query = new QueueMetadataQuery(
        [
            Metadata(
                maximum.Card,
                duration: TimeSpan.MaxValue),
            Metadata(
                fraction.Card,
                duration: TimeSpan.FromMilliseconds(59_800))
        ]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => viewModel.QueueDurationSummary
                == "总时长：512409557:37:10",
            token);

        Assert.DoesNotContain(
            "-",
            viewModel.QueueDurationSummary,
            StringComparison.Ordinal);
        Assert.Equal(
            "512409557:37:10",
            viewModel.QueueDurationSummary[
                "总时长：".Length..]);
    }

    [Fact]
    public async Task Cold_queue_duration_refreshes_after_late_metadata_without_a_revision_change()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioAsset target = Asset("Late duration", 379);
        Guid entryId = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entry],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entryId]);
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            new StoredSession(binding, new(1, snapshot)));
        await using AudioPlaybackSession sessionLifetime = session;
        var metadataReady =
            new TaskCompletionSource<
                IReadOnlyList<LibraryAudioQueueMetadataDto>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var query = new QueueMetadataQuery(
            [],
            (_, cancellationToken) =>
                metadataReady.Task.WaitAsync(cancellationToken));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount == 1
                && viewModel.QueueRows.Count == 1
                && viewModel.QueueDurationSummary
                    == "总时长未知；1 首都没有可用的时长信息。",
            token);
        long revision = session.GetState().QueueRevision;

        metadataReady.TrySetResult(
        [
            Metadata(
                target.Card,
                "Resolved Artist",
                duration: TimeSpan.FromSeconds(61))
        ]);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Single()
                    .QueueMetadataResolved
                && viewModel.QueueDurationSummary == "总时长：1:01",
            token);

        Assert.Equal(
            revision,
            session.GetState().QueueRevision);
        Assert.Equal(
            entryId,
            session.GetState().Queue.CurrentEntryId);
        Assert.Equal(
            "1:01",
            viewModel.QueueRows.Single().DurationText);
    }

    [Fact]
    public async Task Missing_queue_metadata_row_invalidates_only_the_requested_cache()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioAsset unresolved = Asset("Unresolved row", 381);
        AudioAsset visibleAndResolved = Asset(
            "Visible resolved row",
            382);
        Guid unresolvedEntry = Guid.NewGuid();
        Guid resolvedEntry = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry[] entries =
        [
            new(
                unresolvedEntry,
                new AudioAssetReference(
                    unresolved.Card.Id,
                    unresolved.Card.MetadataVersion)),
            new(
                resolvedEntry,
                new AudioAssetReference(
                    visibleAndResolved.Card.Id,
                    visibleAndResolved.Card.MetadataVersion))
        ];
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            entries,
            unresolvedEntry,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [unresolvedEntry, resolvedEntry]);
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            new StoredSession(binding, new(1, snapshot)));
        await using AudioPlaybackSession sessionLifetime = session;
        var metadataReady =
            new TaskCompletionSource<
                IReadOnlyList<LibraryAudioQueueMetadataDto>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var query = new QueueMetadataQuery(
            [],
            (_, cancellationToken) =>
                metadataReady.Task.WaitAsync(cancellationToken));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        LibraryAssetDto durationOnly = unresolved.Card with
        {
            AudioMetadata = new AudioTechnicalMetadata(
                Album: null,
                AlbumArtist: null,
                Artist: null,
                Track: null,
                Disc: null,
                Year: null,
                Duration: TimeSpan.FromSeconds(2),
                Bitrate: null,
                CodecName: "pcm_s16le",
                SampleRate: 16000,
                Channels: 1,
                Title: null)
        };
        LibraryAssetDto resolvedVisible =
            visibleAndResolved.Card with
        {
            AudioMetadata = new AudioTechnicalMetadata(
                Album: new AudioTagMetadata(
                    "Visible Album",
                    AudioMetadataOrigin.FfprobeFormatTags),
                AlbumArtist: null,
                Artist: new AudioTagMetadata(
                    "Visible Artist",
                    AudioMetadataOrigin.FfprobeFormatTags),
                Track: null,
                Disc: null,
                Year: null,
                Duration: null,
                Bitrate: null,
                CodecName: "pcm_s16le",
                SampleRate: 16000,
                Channels: 1,
                Title: AudioTagMetadata.CreateTitle(
                    "Visible Title",
                    AudioMetadataOrigin.FfprobeFormatTags))
        };
        viewModel.UpdateLibraryBrowseWindow(
            [durationOnly, resolvedVisible],
            null);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount == 1
                && viewModel.QueueRows.Count == 2,
            token);
        Assert.True(viewModel.QueueRows.Single(row =>
            row.EntryId == resolvedEntry).QueueMetadataResolved);
        Assert.Equal(
            [unresolved.Card.Id],
            query.Requests.Single());
        Assert.Equal(
            "0:02",
            viewModel.QueueRows.Single(row =>
                row.EntryId == unresolvedEntry).DurationText);

        viewModel.UpdateLibraryBrowseWindow(
            [resolvedVisible],
            null);
        await viewModel.DrainTransportPresentationAsync(token);
        int callsBeforeMissingRow =
            query.CallCount;
        metadataReady.TrySetResult([]);
        await WaitUntilAsync(
            () => viewModel.QueueDurationSummary
                == "总时长未知；2 首都没有可用的时长信息。",
            token);
        await Task.Delay(100, token);

        AudioQueueRow[] rows = viewModel.QueueRows.ToArray();
        Assert.Equal(
            callsBeforeMissingRow,
            query.CallCount);
        Assert.Equal(
            "--:--",
            rows.Single(row =>
                row.EntryId == unresolvedEntry).DurationText);
        Assert.Null(
            rows.Single(row =>
                row.EntryId == unresolvedEntry).SongTitle);
        Assert.Equal(
            "Visible Title",
            rows.Single(row =>
                row.EntryId == resolvedEntry).SongTitle);
    }

    [Fact]
    public async Task Same_version_sparse_row_can_keep_only_a_known_duration()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioAsset target = Asset("Sparse row", 383);
        Guid entryId = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entry],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entryId]);
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            new StoredSession(binding, new(1, snapshot)));
        await using AudioPlaybackSession sessionLifetime = session;
        var metadataReady =
            new TaskCompletionSource<
                IReadOnlyList<LibraryAudioQueueMetadataDto>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var query = new QueueMetadataQuery(
            [],
            (_, cancellationToken) =>
                metadataReady.Task.WaitAsync(cancellationToken));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        LibraryAssetDto visible = target.Card with
        {
            AudioMetadata = new AudioTechnicalMetadata(
                Album: null,
                AlbumArtist: null,
                Artist: null,
                Track: null,
                Disc: null,
                Year: null,
                Duration: TimeSpan.FromSeconds(2),
                Bitrate: null,
                CodecName: "pcm_s16le",
                SampleRate: 16000,
                Channels: 1,
                Title: null)
        };
        viewModel.UpdateLibraryBrowseWindow([visible], null);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount == 1
                && viewModel.QueueRows.Count == 1
                && viewModel.QueueRows.Single().DurationText
                    == "0:02",
            token);

        metadataReady.TrySetResult(
        [
            Metadata(
                target.Card,
                artist: null,
                album: null,
                songTitle: null,
                duration: null)
        ]);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Single()
                    .QueueMetadataResolved
                && viewModel.QueueRows.Single().SongTitle is null,
            token);

        AudioQueueRow row = viewModel.QueueRows.Single();
        Assert.Equal(string.Empty, row.SongTitleText);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioUnknownArtistAlbum),
            row.Subtitle);
        Assert.Equal("0:02", row.DurationText);
        Assert.Equal(
            "总时长：0:02",
            viewModel.QueueDurationSummary);
        Assert.Equal(
            entryId,
            session.GetState().Queue.CurrentEntryId);
    }

    [Fact]
    public async Task Cold_queue_duration_survives_a_sparse_same_version_projection()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioAsset target = Asset("Cold duration", 375);
        Guid entryId = Guid.NewGuid();
        AudioSpaceBinding binding = Binding();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        AudioPersistentSnapshot snapshot = new(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            [entry],
            entryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            [entryId]);
        var session = new AudioPlaybackSession(
            new Access(binding),
            new Player(),
            new StoredSession(binding, new(1, snapshot)));
        await using AudioPlaybackSession sessionLifetime = session;
        var metadataReady =
            new TaskCompletionSource<
                IReadOnlyList<LibraryAudioQueueMetadataDto>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var query = new QueueMetadataQuery(
            [],
            (_, cancellationToken) =>
                metadataReady.Task.WaitAsync(cancellationToken));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        LibraryAssetDto durationOnly = target.Card with
        {
            AudioMetadata = new AudioTechnicalMetadata(
                Album: null,
                AlbumArtist: null,
                Artist: null,
                Track: null,
                Disc: null,
                Year: null,
                Duration: TimeSpan.FromSeconds(2),
                Bitrate: null,
                CodecName: "pcm_s16le",
                SampleRate: 16000,
                Channels: 1,
                Title: null)
        };
        viewModel.UpdateLibraryBrowseWindow(
            [durationOnly],
            null);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount == 1
                && viewModel.QueueRows.Count == 1
                && viewModel.QueueDurationSummary == "总时长：0:02",
            token);

        long revision = session.GetState().QueueRevision;
        viewModel.UpdateLibraryBrowseWindow([], null);
        await viewModel.DrainTransportPresentationAsync(token);
        Assert.Equal(
            "0:02",
            viewModel.QueueRows.Single().DurationText);

        metadataReady.TrySetResult(
        [
            Metadata(
                target.Card,
                "Resolved Artist",
                duration: null)
        ]);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Single()
                    .QueueMetadataResolved
                && viewModel.QueueRows.Single().Subtitle.Contains(
                    "Resolved Artist",
                    StringComparison.Ordinal),
            token);

        Assert.Equal(
            "0:02",
            viewModel.QueueRows.Single().DurationText);
        Assert.Equal(
            "总时长：0:02",
            viewModel.QueueDurationSummary);
        Assert.Equal(
            revision,
            session.GetState().QueueRevision);
        Assert.Equal(
            entryId,
            session.GetState().Queue.CurrentEntryId);
    }

    [Fact]
    public async Task Queue_duration_ignores_a_different_metadata_version()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioAsset target = Asset("Versioned duration", 376);
        Guid entryId = Guid.NewGuid();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player());
        await using AudioPlaybackSession sessionLifetime = session;
        await session.SetQueueAsync(
            [entry],
            entryId,
            token);
        var query = new QueueMetadataQuery(
        [
            new(
                target.Card.Id,
                target.Card.MetadataVersion + 1,
                target.Card.DisplayName,
                "Wrong version artist",
                null,
                true,
                null,
                TimeSpan.FromSeconds(10))
        ]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => query.CallCount == 1
                && viewModel.QueueRows.Count == 1,
            token);

        Assert.Equal(
            "--:--",
            viewModel.QueueRows.Single().DurationText);
        Assert.Equal(
            "总时长未知；1 首都没有可用的时长信息。",
            viewModel.QueueDurationSummary);
        Assert.DoesNotContain(
            "Wrong version artist",
            viewModel.QueueRows.Single().Subtitle,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Queue_duration_empty_and_all_unknown_states_are_distinct()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioAsset target = Asset("Unknown only", 377);
        Guid entryId = Guid.NewGuid();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            new Player());
        await using AudioPlaybackSession sessionLifetime = session;
        await session.SetQueueAsync(
            [entry],
            entryId,
            token);
        var query = new QueueMetadataQuery(
        [
            Metadata(target.Card, "Known Artist")
        ]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Single()
                    .QueueMetadataResolved
                && viewModel.QueueDurationSummary
                    == "总时长未知；1 首都没有可用的时长信息。",
            token);

        Assert.Equal(
            "--:--",
            viewModel.QueueRows.Single().DurationText);
        await viewModel.ClearQueueCommand.ExecuteAsync(null);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Count == 0,
            token);

        Assert.Equal(
            string.Empty,
            viewModel.QueueDurationSummary);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.QueueDurationSummaryVisibility);
    }

    [Fact]
    public async Task Tick_changes_do_not_rebuild_or_retotal_queue_durations()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioAsset target = Asset("Tick duration", 378);
        Guid entryId = Guid.NewGuid();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player);
        await using AudioPlaybackSession sessionLifetime = session;
        await session.SetQueueAsync(
            [entry],
            entryId,
            token);
        await session.PlayAsync(token);
        var query = new QueueMetadataQuery(
        [
            Metadata(
                target.Card,
                duration: TimeSpan.FromSeconds(1))
        ]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Single()
                    .QueueMetadataResolved
                && viewModel.QueueDurationSummary == "总时长：0:01",
            token);
        AudioQueueRow row = viewModel.QueueRows.Single();
        string summary = viewModel.QueueDurationSummary;

        player.PublishObservation(
            AudioPlaybackState.Playing,
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(30));
        await viewModel.DrainTransportPresentationAsync(token);

        Assert.Same(row, viewModel.QueueRows.Single());
        Assert.Equal(summary, viewModel.QueueDurationSummary);
        Assert.Equal("0:01", viewModel.QueueRows.Single().DurationText);
        Assert.Equal(
            TimeSpan.FromSeconds(30),
            session.GetState().Duration);
    }

    [Fact]
    public async Task Successful_playback_rate_change_preserves_queue_duration_projection()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        AudioAsset target = Asset("Rate duration", 380);
        Guid entryId = Guid.NewGuid();
        AudioQueueEntry entry = new(
            entryId,
            new AudioAssetReference(
                target.Card.Id,
                target.Card.MetadataVersion));
        var player = new Player();
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player);
        await using AudioPlaybackSession sessionLifetime = session;
        await session.SetQueueAsync(
            [entry],
            entryId,
            token);
        var query = new QueueMetadataQuery(
        [
            Metadata(
                target.Card,
                "Rate Artist",
                duration: TimeSpan.FromSeconds(61))
        ]);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session),
            query);
        await viewModel.InitializeAsync(token);
        await WaitUntilAsync(
            () => viewModel.QueueRows.Single()
                    .QueueMetadataResolved
                && viewModel.QueueDurationSummary == "总时长：1:01",
            token);
        AudioQueueRow row = viewModel.QueueRows.Single();
        long revision = session.GetState().QueueRevision;

        await PreparePlaybackRateAsync(
            viewModel,
            session,
            token);
        Assert.True(await viewModel.SetPlaybackRateAsync(
            1.25,
            token));
        await viewModel.DrainTransportPresentationAsync(token);

        Assert.Same(row, viewModel.QueueRows.Single());
        Assert.Equal("1:01", viewModel.QueueRows.Single().DurationText);
        Assert.Equal(
            "总时长：1:01",
            viewModel.QueueDurationSummary);
        Assert.Equal(
            revision,
            session.GetState().QueueRevision);
        Assert.Equal(
            1.25,
            session.GetState().PlaybackRate);
    }

    private static async Task<(
        AudioPlayerViewModel ViewModel,
        AudioPlaybackSession Session,
        Player Player,
        Guid FirstEntry,
        Guid SecondEntry,
        Guid FirstAsset,
        Guid SecondAsset)> CurrentPausedPairAsync(
        CancellationToken cancellationToken)
    {
        AudioAsset first = Asset("Same title", 41);
        AudioAsset second = Asset("Same title", 42);
        Guid firstEntry = Guid.NewGuid();
        Guid secondEntry = Guid.NewGuid();
        AudioQueueEntry[] entries =
        [
            new(
                firstEntry,
                new AudioAssetReference(
                    first.Card.Id,
                    first.Card.MetadataVersion)),
            new(
                secondEntry,
                new AudioAssetReference(
                    second.Card.Id,
                    second.Card.MetadataVersion))
        ];
        var player = new Player
        {
            PlayState = AudioPlaybackState.Paused
        };
        var session = new AudioPlaybackSession(
            new Access(Binding()),
            player);
        await session.SetQueueAsync(
            entries,
            firstEntry,
            cancellationToken);
        await session.PlayAsync(cancellationToken);
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(session));
        await viewModel.InitializeAsync(cancellationToken);
        await WaitUntilAsync(
            () => viewModel.CurrentEntryId == firstEntry,
            cancellationToken);
        return (
            viewModel,
            session,
            player,
            firstEntry,
            secondEntry,
            first.Card.Id,
            second.Card.Id);
    }

    private static async Task PreparePlaybackRateAsync(
        AudioPlayerViewModel viewModel,
        AudioPlaybackSession session,
        CancellationToken cancellationToken)
    {
        await viewModel.TogglePlayPauseAsync(cancellationToken);
        DateTimeOffset deadline =
            DateTimeOffset.UtcNow.AddSeconds(5);
        while (!viewModel.CanAdjustPlaybackRate
            && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(10, cancellationToken);
        }
        AudioSessionState state = session.GetState();
        Assert.True(
            viewModel.CanAdjustPlaybackRate,
            "Playback rate was not available. "
            + $"SessionSupport={session.SupportsPlaybackRate}, "
            + $"SessionCanSet={session.CanSetPlaybackRate}, "
            + $"State={state.State}, "
            + $"Current={state.Queue.CurrentEntryId}, "
            + $"Source={state.Source}, "
            + $"PlaybackRate={state.PlaybackRate}, "
            + $"Status={viewModel.StatusMessage}");
    }

    private sealed record QueueSwitchFixture(
        AudioPlayerViewModel ViewModel,
        ControlledDispatcher Dispatcher,
        AudioPlaybackSession Session,
        Player Player,
        Access Access);

    private static async Task<QueueSwitchFixture>
        QueueSwitchFixtureAsync(
            AudioQueueEntry[] entries,
            Guid currentEntryId,
            IReadOnlyList<LibraryAudioQueueMetadataDto> metadata,
            CancellationToken cancellationToken)
    {
        AudioSpaceBinding binding = Binding();
        var snapshot = new AudioPersistentSnapshot(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            entries,
            currentEntryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            entries.Select(entry => entry.EntryId).ToArray());
        var store = new StoredSession(binding, new(1, snapshot));
        var player = new Player();
        var access = new Access(binding);
        var session = new AudioPlaybackSession(access, player, store);
        var dispatcher = new ControlledDispatcher();
        var viewModel = new AudioPlayerViewModel(
            dispatcher,
            UiStringTestData.Library(),
            new Provider(session),
            new QueueMetadataQuery(metadata));
        viewModel.UpdateLibraryBrowseWindow([], null);
        await viewModel.InitializeAsync(cancellationToken);
        await DrainUntilAsync(
            dispatcher,
            () => viewModel.QueueRows.Count == entries.Length
                && viewModel.QueueRows.All(row =>
                    row.QueueMetadataResolved),
            cancellationToken);
        return new(
            viewModel,
            dispatcher,
            session,
            player,
            access);
    }

    private static async Task DrainUntilAsync(
        ControlledDispatcher dispatcher,
        Func<bool> condition,
        CancellationToken cancellationToken)
    {
        await WaitUntilAsync(
            () =>
            {
                if (dispatcher.PendingCount > 0)
                {
                    dispatcher.Drain();
                }
                return condition();
            },
            cancellationToken);
        if (dispatcher.PendingCount > 0)
        {
            dispatcher.Drain();
        }
    }

    private static AudioAsset Asset(string name, int seed) => new(
        new(
            Guid.Parse($"00000000-0000-0000-0000-{seed:000000000000}"),
            name,
            name,
            MediaKind.Audio,
            new DateTimeOffset(2026, 10, 28, 0, 0, 0, TimeSpan.Zero)
                .AddSeconds(seed),
            seed),
        new string('A', 64));

    private static LibraryAudioQueueMetadataDto Metadata(
        LibraryAssetDto card,
        string? artist = null,
        string? album = null,
        string? songTitle = null,
        TimeSpan? duration = null) =>
        new(
            card.Id,
            card.MetadataVersion,
            card.DisplayName,
            artist,
            album,
            true,
            songTitle,
            duration);

    private static AudioQueueEntry Entry(Guid entryId) => new(
        entryId,
        new AudioAssetReference(Guid.NewGuid(), 1));

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        CancellationToken cancellationToken)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException("Condition was not reached.");
            }

            await Task.Delay(10, cancellationToken);
        }
    }

    private static Task<AudioLibraryBatchAppendResult?> AppendBatchAsync(
        AudioPlayerViewModel viewModel,
        IReadOnlyList<LibrarySelectionEntry> selection,
        CancellationToken cancellationToken) =>
        viewModel.AppendLibrarySelectionToQueueAsync(
                selection,
                () => true,
                cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

    private static LibraryAssetDetailsDto Details(
        LibraryAssetDto card,
        string? artist = null,
        string? album = null,
        string? albumArtist = null,
        string? track = null,
        string? disc = null,
        string? year = null,
        string? songTitle = null)
    {
        var owner = new MetadataOwner(MetadataOwnerKind.MediaAsset, card.Id);
        AudioTagMetadata? artistTag = artist is null
            ? null
            : new(artist, AudioMetadataOrigin.FfprobeFormatTags);
        AudioTagMetadata? albumTag = album is null
            ? null
            : new(album, AudioMetadataOrigin.FfprobeFormatTags);
        AudioTagMetadata? albumArtistTag = albumArtist is null
            ? null
            : new(albumArtist, AudioMetadataOrigin.FfprobeStreamTags);
        AudioTagMetadata? trackTag = track is null
            ? null
            : new(track, AudioMetadataOrigin.FfprobeStreamTags);
        AudioTagMetadata? discTag = disc is null
            ? null
            : new(disc, AudioMetadataOrigin.FfprobeStreamTags);
        AudioTagMetadata? yearTag = year is null
            ? null
            : new(year, AudioMetadataOrigin.FfprobeStreamTags);
        AudioTagMetadata? titleTag = songTitle is null
            ? null
            : AudioTagMetadata.CreateTitle(
                songTitle,
                AudioMetadataOrigin.FfprobeFormatTags);
        return new(
            card,
            new MetadataDocument(owner, card.DisplayName, [], null, [], 0),
            3,
            new string('A', 64),
            new AudioTechnicalMetadata(
                albumTag,
                albumArtistTag,
                artistTag,
                trackTag,
                discTag,
                yearTag,
                TimeSpan.FromMinutes(1),
                192000,
                "flac",
                48000,
                2,
                titleTag));
    }

    private static AudioSpaceBinding Binding() => new(
        WriterSessionReference.ForLegacy(
            new LegacyOwnerInstanceId(Guid.NewGuid()),
            Guid.NewGuid(),
            Guid.NewGuid()),
        new RootIdentity(1, "00000000000000000000000000000001"),
        Path.Combine(AppContext.BaseDirectory, "audio.db"),
        Path.Combine(AppContext.BaseDirectory, "audio-library"));

    private static void AssertDependentNotifications(
        IReadOnlyDictionary<string, List<bool>> notifications,
        bool expected)
    {
        foreach ((string property, List<bool> values) in notifications)
        {
            Assert.NotEmpty(values);
            Assert.Equal(expected, values[^1]);
        }
    }

    private sealed record AudioAsset(
        LibraryAssetDto Card,
        string Sha256);

    private sealed class QueueMetadataQuery(
        IReadOnlyList<LibraryAudioQueueMetadataDto> rows,
        Func<
            IReadOnlyCollection<Guid>,
            CancellationToken,
            Task<IReadOnlyList<LibraryAudioQueueMetadataDto>>>?
            resolver = null)
        : ILibraryQueryService
    {
        private readonly object _sync = new();
        private readonly List<Guid[]> _requests = [];

        public int CallCount
        {
            get
            {
                lock (_sync)
                {
                    return _requests.Count;
                }
            }
        }

        public IReadOnlyList<Guid[]> Requests
        {
            get
            {
                lock (_sync)
                {
                    return _requests
                        .Select(request => request.ToArray())
                        .ToArray();
                }
            }
        }

        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken)
        {
            _ = query;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<LibraryAssetDto>>([]);
        }

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            _ = assetId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<LibraryAssetDetailsDto?>(null);
        }

        public Task<IReadOnlyList<LibraryAudioQueueMetadataDto>>
            GetAudioQueueMetadataAsync(
                IReadOnlyCollection<Guid> assetIds,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Guid[] requested = assetIds.Distinct().ToArray();
            lock (_sync)
            {
                _requests.Add(requested);
            }
            if (resolver is not null)
                return resolver(requested, cancellationToken);
            return Task.FromResult<
                IReadOnlyList<LibraryAudioQueueMetadataDto>>(
                rows.Where(row =>
                    requested.Contains(row.AssetId))
                    .ToArray());
        }
    }

    private sealed class BlockingLibraryQuery(
        EfLibraryQueryStore inner) : ILibraryQueryService
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken) =>
            inner.SearchAsync(query, cancellationToken);

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken) =>
            inner.GetDetailsAsync(assetId, cancellationToken);

        public async Task<IReadOnlyList<LibraryAudioQueueMetadataDto>>
            GetAudioQueueMetadataAsync(
                IReadOnlyCollection<Guid> assetIds,
                CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return await inner.GetAudioQueueMetadataAsync(
                assetIds,
                cancellationToken);
        }
    }

    private sealed class SqliteContextFactory(string databasePath)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(
                        new SqliteConnectionStringBuilder
                        {
                            DataSource = databasePath,
                            Pooling = false,
                            ForeignKeys = true
                        }.ToString())
                    .Options);

        public Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreateDbContext());
        }
    }

    private sealed class Provider(AudioPlaybackSession session)
        : IAudioLibrarySessionProvider
    {
        public int GetCalls { get; private set; }

        public Task<AudioPlaybackSession> GetOrCreateAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            GetCalls++;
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

    private sealed class DeferredFailureProvider(Exception failure)
        : IAudioLibrarySessionProvider
    {
        private readonly TaskCompletionSource<AudioPlaybackSession> _completion = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AudioPlaybackSession> GetOrCreateAsync(
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            Started.TrySetResult();
            return _completion.Task;
        }

        public void Fail() => _completion.TrySetException(failure);
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Enqueue(Action callback)
        {
            ArgumentNullException.ThrowIfNull(callback);
            callback();
        }
    }

    private sealed class ControlledDispatcher : IUiDispatcher
    {
        private readonly object _sync = new();
        private readonly Queue<Action> _callbacks = new();

        public int PendingCount
        {
            get
            {
                lock (_sync)
                {
                    return _callbacks.Count;
                }
            }
        }

        public void Enqueue(Action callback)
        {
            ArgumentNullException.ThrowIfNull(callback);
            lock (_sync)
            {
                _callbacks.Enqueue(callback);
            }
        }

        public void Drain()
        {
            while (true)
            {
                Action? callback;
                lock (_sync)
                {
                    if (_callbacks.Count == 0)
                        return;
                    callback = _callbacks.Dequeue();
                }
                callback();
            }
        }
    }

    private sealed class RecordingSystemMediaTransportAdapter
        : ISystemMediaTransportAdapter
    {
        private readonly object _sync = new();
        private int _initializeCount;
        private int _clearCount;
        private int _disposeCount;
        private AudioTransportPresentation? _lastPublished;

        public event Action<AudioTransportRequest>? ControlRequested;

        public int InitializeCount
        {
            get
            {
                lock (_sync)
                {
                    return _initializeCount;
                }
            }
        }

        public int ClearCount
        {
            get
            {
                lock (_sync)
                {
                    return _clearCount;
                }
            }
        }

        public int DisposeCount
        {
            get
            {
                lock (_sync)
                {
                    return _disposeCount;
                }
            }
        }

        public AudioTransportPresentation? LastPublished
        {
            get
            {
                lock (_sync)
                {
                    return _lastPublished;
                }
            }
        }

        public Task InitializeAsync(
            nint windowHandle,
            CancellationToken cancellationToken)
        {
            _ = windowHandle;
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                _initializeCount++;
            }
            return Task.CompletedTask;
        }

        public void Publish(AudioTransportPresentation presentation)
        {
            lock (_sync)
            {
                _lastPublished = presentation;
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                _clearCount++;
            }
        }

        public ValueTask DisposeAsync()
        {
            lock (_sync)
            {
                _disposeCount++;
            }
            return ValueTask.CompletedTask;
        }

        public void Raise(AudioTransportRequest request) =>
            ControlRequested?.Invoke(request);
    }

    private sealed class Access(AudioSpaceBinding binding) : IAudioSourceAccess
    {
        public AudioSpaceBinding Binding { get; } = binding;
        public bool SourceUnavailable { get; set; }
        public int OpenCalls { get; private set; }
        public List<Lease> Leases { get; } = [];

        public Task<IAudioSourceLease> OpenAsync(
            AudioAssetReference asset,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OpenCalls++;
            if (SourceUnavailable)
                throw new AudioException(AudioErrorCode.SourceUnavailable);
            var lease = new Lease(
                Binding,
                new(
                    asset.AssetId,
                    asset.ExpectedMetadataVersion,
                    new string('A', 64),
                    8));
            Leases.Add(lease);
            return Task.FromResult<IAudioSourceLease>(lease);
        }
    }

    private sealed class StoredSession(
        AudioSpaceBinding binding,
        AudioStoredSession stored) : IAudioQueueProgressStore
    {
        public AudioSpaceBinding Binding { get; } = binding;
        public int LoadCalls { get; private set; }

        public Task<AudioStoredSession?> LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LoadCalls++;
            return Task.FromResult<AudioStoredSession?>(stored);
        }

        public Task<AudioStateSaveResult> SaveAsync(
            long expectedRevision,
            AudioPersistentSnapshot snapshot,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new AudioStateSaveResult(
                AudioStateSaveStatus.Saved,
                expectedRevision + 1));
        }
    }

    private sealed class BlockingStoredSession(AudioSpaceBinding binding)
        : IAudioQueueProgressStore
    {
        private readonly TaskCompletionSource _release = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public AudioSpaceBinding Binding { get; } = binding;
        public TaskCompletionSource LoadStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<AudioStoredSession?> LoadAsync(
            CancellationToken cancellationToken)
        {
            LoadStarted.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            return null;
        }

        public Task<AudioStateSaveResult> SaveAsync(
            long expectedRevision,
            AudioPersistentSnapshot snapshot,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new AudioStateSaveResult(
                AudioStateSaveStatus.Saved,
                expectedRevision + 1));
        }
    }

    private sealed class MutableStoredSession(
        AudioSpaceBinding binding) : IAudioQueueProgressStore
    {
        private readonly object _sync = new();
        private AudioStoredSession? _stored;

        public AudioSpaceBinding Binding { get; } = binding;
        public bool ConflictNextSave { get; set; }
        public bool FailNextSave { get; set; }

        public Task<AudioStoredSession?> LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
                return Task.FromResult(_stored);
        }

        public Task<AudioStateSaveResult> SaveAsync(
            long expectedRevision,
            AudioPersistentSnapshot snapshot,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                if (FailNextSave)
                {
                    FailNextSave = false;
                    throw new IOException(
                        "synthetic persistence failure");
                }
                long actual =
                    _stored?.Revision ?? 0;
                if (ConflictNextSave)
                {
                    ConflictNextSave = false;
                    return Task.FromResult(
                        new AudioStateSaveResult(
                            AudioStateSaveStatus.VersionConflict,
                            actual));
                }
                if (expectedRevision != actual)
                {
                    return Task.FromResult(
                        new AudioStateSaveResult(
                            AudioStateSaveStatus.VersionConflict,
                            actual));
                }
                _stored = new(
                    actual + 1,
                    snapshot);
                return Task.FromResult(
                    new AudioStateSaveResult(
                        AudioStateSaveStatus.Saved,
                        actual + 1));
            }
        }
    }

    private sealed class BlockingSaveStoredSession(
        AudioSpaceBinding binding) : IAudioQueueProgressStore
    {
        private readonly object _sync = new();
        private long _revision;

        public AudioSpaceBinding Binding { get; } = binding;
        public bool BlockSaves { get; set; }
        public bool ConflictNextSave { get; set; }
        public TaskCompletionSource SaveStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseSave { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AudioStoredSession?> LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<AudioStoredSession?>(null);
        }

        public async Task<AudioStateSaveResult> SaveAsync(
            long expectedRevision,
            AudioPersistentSnapshot snapshot,
            CancellationToken cancellationToken)
        {
            _ = snapshot;
            if (BlockSaves)
            {
                SaveStarted.TrySetResult();
                await ReleaseSave.Task.WaitAsync(cancellationToken);
            }

            lock (_sync)
            {
                if (ConflictNextSave)
                {
                    ConflictNextSave = false;
                    return new AudioStateSaveResult(
                        AudioStateSaveStatus.VersionConflict,
                        _revision);
                }
                if (expectedRevision != _revision)
                {
                    return new AudioStateSaveResult(
                        AudioStateSaveStatus.VersionConflict,
                        _revision);
                }

                _revision++;
                return new AudioStateSaveResult(
                    AudioStateSaveStatus.Saved,
                    _revision);
            }
        }
    }

    private sealed class DeferredFaultingStoredSession(
        AudioSpaceBinding binding,
        Exception failure) : IAudioQueueProgressStore
    {
        private readonly TaskCompletionSource<AudioStoredSession?> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public AudioSpaceBinding Binding { get; } = binding;
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AudioStoredSession?> LoadAsync(
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            Started.TrySetResult();
            return _completion.Task;
        }

        public Task<AudioStateSaveResult> SaveAsync(
            long expectedRevision,
            AudioPersistentSnapshot snapshot,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new AudioStateSaveResult(
                AudioStateSaveStatus.Saved,
                expectedRevision + 1));
        }

        public void Fail() => _completion.TrySetException(failure);
    }

    private sealed class Lease(
        AudioSpaceBinding binding,
        AudioSourceVersion version) : IAudioSourceLease
    {
        public AudioSpaceBinding Binding { get; } = binding;
        public AudioSourceVersion Version { get; } = version;
        public Stream Content { get; } =
            new MemoryStream(new byte[8], writable: false);
        public string? ContentType => "audio/flac";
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
        public AudioPlaybackState PlayState { get; init; } =
            AudioPlaybackState.Playing;
        public AudioPlaybackState SeekState { get; init; } =
            AudioPlaybackState.Paused;
        public TaskCompletionSource? PlayGate { get; set; }
        public TaskCompletionSource PlayStarted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public int PrepareCalls { get; private set; }
        public int PlayCalls { get; private set; }
        public int SeekCalls { get; private set; }
        public int VolumeCalls { get; private set; }
        public int PlaybackRateCalls { get; private set; }
        public int StopCalls { get; private set; }
        public TimeSpan? LastSeekPosition { get; private set; }
        public Guid CurrentPlaybackId { get; private set; }
        public Func<
            double,
            bool,
            CancellationToken,
            Task<AudioPlaybackSettings>>? VolumeHook
        {
            get;
            set;
        }
        public List<AudioPlaybackSettings> VolumeRequests { get; } = [];
        public Func<Guid, double, CancellationToken,
            Task<AudioPlaybackRateSettings>>?
            PlaybackRateHook
        {
            get;
            set;
        }
        public List<double> PlaybackRateRequests { get; } = [];
        public double PlaybackRate { get; set; } =
            AudioPlaybackRateOptions.Default;

        public Task<AudioPlaybackObservation> PrepareAsync(
            Guid playbackId,
            IAudioSourceLease source,
            TimeSpan? resumePosition,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = source;
            PrepareCalls++;
            CurrentPlaybackId = playbackId;
            return Task.FromResult(new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Paused,
                resumePosition ?? TimeSpan.Zero,
                TimeSpan.FromMinutes(1),
                PlaybackRate: PlaybackRate));
        }

        public async Task<AudioPlaybackObservation> PlayAsync(
            Guid playbackId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlayCalls++;
            CurrentPlaybackId = playbackId;
            PlayStarted.TrySetResult();
            if (PlayGate is not null)
                await PlayGate.Task.WaitAsync(cancellationToken);
            return Publish(new AudioPlaybackObservation(
                playbackId,
                PlayState,
                TimeSpan.Zero,
                TimeSpan.FromMinutes(1),
                PlaybackRate: PlaybackRate));
        }

        public Task<AudioPlaybackObservation> PauseAsync(
            Guid playbackId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Publish(new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Paused,
                TimeSpan.Zero,
                TimeSpan.FromMinutes(1),
                PlaybackRate: PlaybackRate)));
        }

        public Task<AudioPlaybackObservation> SeekAsync(
            Guid playbackId,
            TimeSpan position,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SeekCalls++;
            LastSeekPosition = position;
            return Task.FromResult(Publish(new AudioPlaybackObservation(
                playbackId,
                SeekState,
                position,
                TimeSpan.FromMinutes(1),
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
            var request = new AudioPlaybackSettings(volume, isMuted);
            VolumeRequests.Add(request);
            return VolumeHook?.Invoke(
                    volume,
                    isMuted,
                    cancellationToken)
                ?? Task.FromResult(request);
        }

        public Task<AudioPlaybackRateSettings> SetPlaybackRateAsync(
            Guid playbackId,
            double rate,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlaybackRateCalls++;
            PlaybackRateRequests.Add(rate);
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

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public void PublishTick(TimeSpan position) =>
            PublishObservation(
                AudioPlaybackState.Playing,
                position,
                TimeSpan.FromMinutes(1));

        public void PublishObservation(
            AudioPlaybackState state,
            TimeSpan? position,
            TimeSpan? duration) =>
            Publish(new AudioPlaybackObservation(
                CurrentPlaybackId,
                state,
                position,
                duration,
                PlaybackRate: PlaybackRate));

        public void PublishObservationFor(
            Guid playbackId,
            AudioPlaybackState state,
            TimeSpan? position,
            TimeSpan? duration) =>
            Publish(new AudioPlaybackObservation(
                playbackId,
                state,
                position,
                duration,
                PlaybackRate: PlaybackRate));

        private AudioPlaybackObservation Publish(
            AudioPlaybackObservation observation)
        {
            PlaybackChanged?.Invoke(observation);
            return observation;
        }
    }

    private sealed class GatedLibraryNavigationAdapter(
        ShellViewModel shell) : ILibraryAssetNavigationAdapter
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public Guid? SelectedAssetId { get; private set; }
        public int OpenCalls { get; private set; }

        public async Task<SearchNavigationResult> OpenLibraryAssetAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            OpenCalls++;
            long version = shell.BeginPageNavigation();
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            SelectedAssetId = assetId;
            return shell.TryCommitPageNavigation(version, "library")
                ? new SearchNavigationResult(
                    SearchNavigationOutcome.Opened,
                    NavigationVersion: version)
                : new SearchNavigationResult(
                    SearchNavigationOutcome.Superseded,
                    NavigationVersion: version);
        }
    }

    private sealed class ReadyStartupCoordinator : IStartupCoordinator
    {
        public StartupStatus Current { get; } = new(
            StartupState.Ready,
            "Ready",
            []);

        public event EventHandler<StartupStatus>? StatusChanged
        {
            add { }
            remove { }
        }

        public Task InitializeAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }
}

internal static class AudioTransportViewModelTestExtensions
{
    public static Task ExecuteTransportCommandAsync(
        this AudioPlayerViewModel viewModel,
        AudioTransportTicket ticket,
        AudioTransportRequest request,
        CancellationToken cancellationToken) =>
        viewModel.ExecuteTransportCommandAsync(
            ticket,
            new AudioTransportAdmission(ticket),
            request,
            cancellationToken);
}
