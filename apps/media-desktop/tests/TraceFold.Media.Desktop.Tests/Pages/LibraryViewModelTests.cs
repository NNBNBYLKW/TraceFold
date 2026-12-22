using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Startup;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Reading;
using TraceFold.Media.Desktop.Search;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Shell;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Domain.Metadata;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class LibraryViewModelTests
{
    [Fact]
    public async Task Library_album_append_uses_the_complete_production_album_loader()
    {
        Guid selectedId =
            Guid.Parse("9a000000-0000-4000-8000-000000000001");
        Guid companionId =
            Guid.Parse("9a000000-0000-4000-8000-000000000002");
        LibraryAssetDto selected = new(
            selectedId,
            "visible-track.wav",
            "Visible track",
            MediaKind.Audio,
            DateTimeOffset.Parse("2026-12-06T07:00:00Z"),
            MetadataVersion: 3,
            LifecycleVersion: 1,
            LifecycleState: LibraryLifecycleState.Active);
        AudioTechnicalMetadata metadata = new(
            new(
                "Shared album",
                AudioMetadataOrigin.FfprobeFormatTags),
            new(
                "Shared album artist",
                AudioMetadataOrigin.FfprobeStreamTags),
            new("Artist", AudioMetadataOrigin.FfprobeFormatTags),
            new("1", AudioMetadataOrigin.FfprobeStreamTags),
            new("1", AudioMetadataOrigin.FfprobeStreamTags),
            new("2026", AudioMetadataOrigin.FfprobeStreamTags),
            TimeSpan.FromMinutes(1),
            192000,
            "wav",
            48000,
            2);
        LibraryAssetDto companion = new(
            companionId,
            "hidden-track.wav",
            "Hidden track",
            MediaKind.Audio,
            DateTimeOffset.Parse("2026-12-06T07:01:00Z"),
            MetadataVersion: 3,
            LifecycleVersion: 1,
            LifecycleState: LibraryLifecycleState.Active,
            AudioMetadata: metadata with
            {
                Track = new(
                    "2",
                    AudioMetadataOrigin.FfprobeStreamTags)
            });
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(selected);
        library.AudioMetadataByAssetId[selectedId] = metadata;
        library.AlbumTracks.Add(
            selected with { AudioMetadata = metadata });
        library.AlbumTracks.Add(companion);
        AudioSpaceBinding binding = new(
            WriterSessionReference.ForLegacy(
                new LegacyOwnerInstanceId(Guid.NewGuid()),
                Guid.NewGuid(),
                Guid.NewGuid()),
            new RootIdentity(
                1,
                "00000000000000000000000000000001"),
            Path.Combine(AppContext.BaseDirectory, "album-route.db"),
            Path.Combine(AppContext.BaseDirectory, "album-route-library"));
        var session = new AudioPlaybackSession(
            new NeverOpenedAudioAccess(binding),
            new NeverPlayedAudioAdapter());
        var audio = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new FixedAudioSessionProvider(session));
        LibraryViewModel viewModel = CreateViewModel(
            library,
            audioPlayer: audio);
        CancellationToken token =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(token);

        LibraryCardViewModel selectedCard = Assert.Single(
            viewModel.Items,
            item => item.Id == selectedId);
        await viewModel.SelectAsync(selectedCard, token);
        Assert.True(audio.CanAppendAlbum);
        await audio.AppendAlbumCommand.ExecuteAsync(null);

        LibraryAudioAlbumQuery query = Assert.Single(
            library.AlbumQueries);
        Assert.Equal("Shared album", query.Album);
        Assert.Equal(
            "Shared album artist",
            query.AlbumArtist);
        Assert.Equal(
            [selectedId, companionId],
            session.GetState().Queue.Entries
                .Select(entry => entry.EntryId));
        Assert.Equal(
            AudioPlaybackState.Paused,
            session.GetState().State);
    }

    [Fact]
    public async Task Library_batch_append_uses_query_order_and_preserves_selection_scene()
    {
        var fixture = CreateBatchAudioFixture("append-success");
        LibraryViewModel viewModel = fixture.ViewModel;
        CancellationToken token =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(token);
        LibraryCardViewModel first = viewModel.Items.Single(
            item => item.Id == fixture.FirstId);
        LibraryCardViewModel third = viewModel.Items.Single(
            item => item.Id == fixture.ThirdId);
        viewModel.ReplaceSelectionFromGrid([third, first]);

        Assert.Equal(
            [fixture.FirstId, fixture.ThirdId],
            viewModel.Selection.SelectedIds);
        Assert.True(viewModel.CanAppendSelectedAudioToQueue);
        Assert.True(
            viewModel.AppendSelectedAudioToQueueCommand.CanExecute(null));
        fixture.Provider.Release();

        await viewModel.AppendSelectedAudioToQueueCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), token);

        AudioSessionState state = fixture.Session.GetState();
        Assert.Equal(
            [fixture.FirstId, fixture.ThirdId],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(
            fixture.FirstId,
            state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, state.State);
        Assert.Equal(
            string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiStringTestData.Library().Get(
                    UiTextKey.AudioBatchAppendAddedToEmptyFormat),
                2),
            viewModel.BatchAudioAppendStatusMessage);
        Assert.Equal(
            Visibility.Visible,
            viewModel.BatchAudioAppendStatusVisibility);
        Assert.Equal(
            [fixture.FirstId, fixture.ThirdId],
            viewModel.Selection.SelectedIds);
        Assert.Equal(2, viewModel.Selection.SelectedCount);

        await using AudioPlaybackSession session = fixture.Session;
        await viewModel.AppendSelectedAudioToQueueCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.Equal(
            string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiStringTestData.Library().Get(
                    UiTextKey.AudioBatchAppendAlreadyQueuedFormat),
                2),
            viewModel.BatchAudioAppendStatusMessage);
        Assert.Equal(
            state.QueueRevision,
            session.GetState().QueueRevision);
        Assert.Equal(
            [fixture.FirstId, fixture.ThirdId],
            session.GetState().Queue.Entries
                .Select(entry => entry.EntryId));
    }

    [Fact]
    public async Task Library_batch_append_disables_mixed_and_unavailable_selections()
    {
        var fixture = CreateBatchAudioFixture("append-unavailable");
        Guid imageId = Guid.Parse(
            "9b000000-0000-4000-8000-000000000005");
        fixture.Library.Result.Add(new LibraryAssetDto(
            imageId,
            "cover.png",
            "Cover",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-12-18T12:05:00Z"),
            MetadataVersion: 4,
            LifecycleVersion: 1,
            LifecycleState: LibraryLifecycleState.Active));
        fixture.Library.Result[1] =
            fixture.Library.Result[1] with
            {
                Availability = LibraryAssetAvailability.ConfirmedMissing
            };
        LibraryViewModel viewModel = fixture.ViewModel;
        CancellationToken token =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(token);
        LibraryCardViewModel first = viewModel.Items.Single(
            item => item.Id == fixture.FirstId);
        LibraryCardViewModel unavailable = viewModel.Items.Single(
            item => item.Id == fixture.SecondId);
        LibraryCardViewModel image = viewModel.Items.Single(
            item => item.Id == imageId);

        viewModel.ReplaceSelectionFromGrid([first, image]);
        Assert.False(viewModel.CanAppendSelectedAudioToQueue);
        Assert.False(
            viewModel.AppendSelectedAudioToQueueCommand.CanExecute(null));
        Assert.False(viewModel.CanPlaySelectedAudioAfterCurrent);
        Assert.False(
            viewModel.PlaySelectedAudioAfterCurrentCommand.CanExecute(null));

        viewModel.ReplaceSelectionFromGrid([first, unavailable]);
        Assert.False(viewModel.CanAppendSelectedAudioToQueue);
        Assert.False(
            viewModel.AppendSelectedAudioToQueueCommand.CanExecute(null));
        Assert.False(viewModel.CanPlaySelectedAudioAfterCurrent);
        Assert.False(
            viewModel.PlaySelectedAudioAfterCurrentCommand.CanExecute(null));
        Assert.Empty(fixture.Session.GetState().Queue.Entries);
        Assert.Equal(2, viewModel.Selection.SelectedCount);
        Assert.True(viewModel.Selection.HasSelection);
        Assert.Equal(string.Empty, viewModel.BatchAudioAppendStatusMessage);
        await using AudioPlaybackSession session = fixture.Session;
    }

    [Fact]
    public async Task Library_batch_append_same_count_selection_change_cancels_inflight_without_late_status()
    {
        var fixture = CreateBatchAudioFixture("append-stale-selection");
        LibraryViewModel viewModel = fixture.ViewModel;
        CancellationToken token =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(token);
        LibraryCardViewModel first = viewModel.Items.Single(
            item => item.Id == fixture.FirstId);
        LibraryCardViewModel second = viewModel.Items.Single(
            item => item.Id == fixture.SecondId);
        LibraryCardViewModel third = viewModel.Items.Single(
            item => item.Id == fixture.ThirdId);
        viewModel.ReplaceSelectionFromGrid([second, first]);
        Assert.True(viewModel.CanAppendSelectedAudioToQueue);

        Task appending =
            viewModel.AppendSelectedAudioToQueueCommand.ExecuteAsync(null);
        await fixture.Provider.Started.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        Assert.False(viewModel.CanAppendSelectedAudioToQueue);
        Assert.False(
            viewModel.AppendSelectedAudioToQueueCommand.CanExecute(null));
        Assert.False(viewModel.CanPlaySelectedAudioAfterCurrent);
        Assert.False(
            viewModel.PlaySelectedAudioAfterCurrentCommand.CanExecute(null));
        viewModel.ReplaceSelectionFromGrid([third, first]);
        Assert.Equal(2, viewModel.Selection.SelectedCount);
        Assert.Equal(
            [fixture.FirstId, fixture.ThirdId],
            viewModel.Selection.SelectedIds);

        fixture.Provider.Release();
        await appending.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);

        Assert.Empty(fixture.Session.GetState().Queue.Entries);
        Assert.Equal(string.Empty, viewModel.BatchAudioAppendStatusMessage);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.BatchAudioAppendStatusVisibility);
        Assert.Equal(2, viewModel.Selection.SelectedCount);
        Assert.True(viewModel.CanAppendSelectedAudioToQueue);
        await using AudioPlaybackSession session = fixture.Session;
    }

    [Fact]
    public async Task Library_batch_append_reload_and_page_stop_cancel_inflight_without_late_status()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        var reloadFixture =
            CreateBatchAudioFixture("append-stale-reload");
        await reloadFixture.ViewModel.LoadAsync(token);
        reloadFixture.ViewModel.ReplaceSelectionFromGrid(
        [
            reloadFixture.ViewModel.Items.Single(
                item => item.Id == reloadFixture.FirstId),
            reloadFixture.ViewModel.Items.Single(
                item => item.Id == reloadFixture.ThirdId)
        ]);
        Task reloadingAppend = reloadFixture.ViewModel
            .AppendSelectedAudioToQueueCommand.ExecuteAsync(null);
        await reloadFixture.Provider.Started.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        await reloadFixture.ViewModel.LoadAsync(token);
        reloadFixture.Provider.Release();
        await reloadingAppend.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        Assert.Empty(reloadFixture.Session.GetState().Queue.Entries);
        Assert.Equal(
            string.Empty,
            reloadFixture.ViewModel.BatchAudioAppendStatusMessage);

        var stopFixture = CreateBatchAudioFixture("append-stale-stop");
        await stopFixture.ViewModel.LoadAsync(token);
        stopFixture.ViewModel.ReplaceSelectionFromGrid(
        [
            stopFixture.ViewModel.Items.Single(
                item => item.Id == stopFixture.FirstId),
            stopFixture.ViewModel.Items.Single(
                item => item.Id == stopFixture.ThirdId)
        ]);
        Task stoppingAppend = stopFixture.ViewModel
            .AppendSelectedAudioToQueueCommand.ExecuteAsync(null);
        await stopFixture.Provider.Started.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        await stopFixture.ViewModel.StopAutomaticRefreshAsync();
        stopFixture.Provider.Release();
        await stoppingAppend.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        Assert.Empty(stopFixture.Session.GetState().Queue.Entries);
        Assert.Equal(
            string.Empty,
            stopFixture.ViewModel.BatchAudioAppendStatusMessage);

        var metadataFixture =
            CreateBatchAudioFixture("append-stale-metadata");
        await metadataFixture.ViewModel.LoadAsync(token);
        metadataFixture.ViewModel.ReplaceSelectionFromGrid(
        [
            metadataFixture.ViewModel.Items.Single(
                item => item.Id == metadataFixture.FirstId),
            metadataFixture.ViewModel.Items.Single(
                item => item.Id == metadataFixture.ThirdId)
        ]);
        Task metadataAppend = metadataFixture.ViewModel
            .AppendSelectedAudioToQueueCommand.ExecuteAsync(null);
        await metadataFixture.Provider.Started.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        metadataFixture.Notifier.Publish(
            LibraryActivityKind.SingleMetadataChanged,
            [metadataFixture.FirstId]);
        metadataFixture.Provider.Release();
        await metadataAppend.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        Assert.Empty(metadataFixture.Session.GetState().Queue.Entries);
        Assert.Equal(
            string.Empty,
            metadataFixture.ViewModel.BatchAudioAppendStatusMessage);
        await using AudioPlaybackSession reloadSession =
            reloadFixture.Session;
        await using AudioPlaybackSession stopSession =
            stopFixture.Session;
        await using AudioPlaybackSession metadataSession =
            metadataFixture.Session;
    }

    [Fact]
    public async Task Library_batch_play_next_moves_and_adds_selected_items_in_display_order()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        BatchPlayNextFixture fixture = await CreateBatchPlayNextFixtureAsync(
            "play-next-move-add",
            token);
        await using AudioPlaybackSession session = fixture.Session;
        LibraryViewModel viewModel = fixture.ViewModel;
        LibraryCardViewModel b = viewModel.Items.Single(
            item => item.Id == fixture.BId);
        LibraryCardViewModel c = viewModel.Items.Single(
            item => item.Id == fixture.CId);
        viewModel.ReplaceSelectionFromGrid([b, c]);

        Assert.Equal(
            [fixture.CId, fixture.BId],
            viewModel.Selection.SelectedIds);
        Assert.True(viewModel.CanPlaySelectedAudioAfterCurrent);
        Assert.True(
            viewModel.PlaySelectedAudioAfterCurrentCommand.CanExecute(null));
        Assert.True(viewModel.CanAppendSelectedAudioToQueue);
        long revisionBefore = session.GetState().QueueRevision;

        await viewModel.PlaySelectedAudioAfterCurrentCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), token);

        AudioSessionState state = session.GetState();
        Assert.Equal(revisionBefore + 1, state.QueueRevision);
        Assert.Collection(
            state.Queue.Entries,
            entry =>
            {
                Assert.Equal(fixture.AEntryId, entry.EntryId);
                Assert.Equal(fixture.AId, entry.Asset.AssetId);
            },
            entry => Assert.Equal(fixture.CId, entry.Asset.AssetId),
            entry =>
            {
                Assert.Equal(fixture.BEntryId, entry.EntryId);
                Assert.Equal(fixture.BId, entry.Asset.AssetId);
            },
            entry =>
            {
                Assert.Equal(fixture.DEntryId, entry.EntryId);
                Assert.Equal(fixture.DId, entry.Asset.AssetId);
            });
        Assert.Equal(fixture.AEntryId, state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, state.State);
        Assert.Equal(
            TimeSpan.FromMilliseconds(12250),
            state.Queue.Progress[fixture.AEntryId].Position);
        Assert.Equal(
            TimeSpan.FromSeconds(60),
            state.Queue.Progress[fixture.AEntryId].Duration);
        Assert.Equal(
            string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiStringTestData.Library().Get(
                    UiTextKey.AudioBatchPlayNextPlacedFormat),
                1,
                1),
            viewModel.BatchAudioPlayNextStatusMessage);
        Assert.Equal(
            Visibility.Visible,
            viewModel.BatchAudioPlayNextStatusVisibility);
        Assert.Equal(string.Empty, viewModel.BatchAudioAppendStatusMessage);
        Assert.Equal(
            [fixture.CId, fixture.BId],
            viewModel.Selection.SelectedIds);
        Assert.Equal(2, viewModel.Selection.SelectedCount);

        long placedRevision = state.QueueRevision;
        await viewModel.PlaySelectedAudioAfterCurrentCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), token);

        Assert.Equal(placedRevision, session.GetState().QueueRevision);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioBatchPlayNextAlreadyPlaced),
            viewModel.BatchAudioPlayNextStatusMessage);
        Assert.Equal(
            [fixture.AId, fixture.CId, fixture.BId, fixture.DId],
            session.GetState().Queue.Entries.Select(entry => entry.Asset.AssetId));
    }

    [Fact]
    public async Task Library_batch_play_next_skips_current_item_when_current_is_selected()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        BatchPlayNextFixture fixture = await CreateBatchPlayNextFixtureAsync(
            "play-next-current-selected",
            token);
        await using AudioPlaybackSession session = fixture.Session;
        LibraryViewModel viewModel = fixture.ViewModel;
        LibraryCardViewModel a = viewModel.Items.Single(
            item => item.Id == fixture.AId);
        LibraryCardViewModel c = viewModel.Items.Single(
            item => item.Id == fixture.CId);
        viewModel.ReplaceSelectionFromGrid([c, a]);

        Assert.Equal(
            [fixture.CId, fixture.AId],
            viewModel.Selection.SelectedIds);
        await viewModel.PlaySelectedAudioAfterCurrentCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), token);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            [fixture.BEntryId, fixture.AEntryId, fixture.CId, fixture.DEntryId],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(fixture.AEntryId, state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, state.State);
        Assert.Equal(
            string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                UiStringTestData.Library().Get(
                    UiTextKey.AudioBatchPlayNextPlacedFormat),
                1,
                0),
            viewModel.BatchAudioPlayNextStatusMessage);
    }

    [Fact]
    public async Task Library_batch_play_next_rejects_missing_current_shuffle_and_repeat_one()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        string unavailable = UiStringTestData.Library().Get(
            UiTextKey.AudioBatchPlayNextUnavailable);
        BatchPlayNextFixture empty = await CreateBatchPlayNextFixtureAsync(
            "play-next-empty",
            token,
            includeQueue: false);
        await using AudioPlaybackSession emptySession = empty.Session;
        empty.ViewModel.ReplaceSelectionFromGrid(
        [
            empty.ViewModel.Items.Single(item => item.Id == empty.BId),
            empty.ViewModel.Items.Single(item => item.Id == empty.CId)
        ]);
        await empty.ViewModel.PlaySelectedAudioAfterCurrentCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Empty(emptySession.GetState().Queue.Entries);
        Assert.Equal(
            unavailable,
            empty.ViewModel.BatchAudioPlayNextStatusMessage);

        BatchPlayNextFixture repeatOne = await CreateBatchPlayNextFixtureAsync(
            "play-next-repeat-one",
            token,
            repeatMode: AudioRepeatMode.One);
        await using AudioPlaybackSession repeatSession = repeatOne.Session;
        await repeatSession.SetPlaybackOptionsAsync(
            AudioRepeatMode.One,
            shuffle: false,
            token);
        repeatOne.ViewModel.ReplaceSelectionFromGrid(
        [
            repeatOne.ViewModel.Items.Single(item => item.Id == repeatOne.BId),
            repeatOne.ViewModel.Items.Single(item => item.Id == repeatOne.CId)
        ]);
        AudioQueueSnapshot repeatBefore = repeatSession.GetState().Queue;
        await repeatOne.ViewModel.PlaySelectedAudioAfterCurrentCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), token);
        AssertQueueUnchanged(
            repeatBefore,
            repeatSession.GetState().Queue);
        Assert.Equal(
            unavailable,
            repeatOne.ViewModel.BatchAudioPlayNextStatusMessage);

        BatchPlayNextFixture shuffle = await CreateBatchPlayNextFixtureAsync(
            "play-next-shuffle",
            token,
            shuffle: true);
        await using AudioPlaybackSession shuffleSession = shuffle.Session;
        await shuffleSession.SetPlaybackOptionsAsync(
            AudioRepeatMode.Off,
            shuffle: true,
            token);
        shuffle.ViewModel.ReplaceSelectionFromGrid(
        [
            shuffle.ViewModel.Items.Single(item => item.Id == shuffle.BId),
            shuffle.ViewModel.Items.Single(item => item.Id == shuffle.CId)
        ]);
        AudioQueueSnapshot shuffleBefore = shuffleSession.GetState().Queue;
        await shuffle.ViewModel.PlaySelectedAudioAfterCurrentCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), token);
        AssertQueueUnchanged(
            shuffleBefore,
            shuffleSession.GetState().Queue);
        Assert.Equal(
            unavailable,
            shuffle.ViewModel.BatchAudioPlayNextStatusMessage);
    }

    [Fact]
    public async Task Library_batch_play_next_rejects_ambiguous_conflicting_and_full_queue_batches()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        BatchPlayNextFixture ambiguous = await CreateBatchPlayNextFixtureAsync(
            "play-next-ambiguous",
            token,
            duplicateB: true);
        await using AudioPlaybackSession ambiguousSession = ambiguous.Session;
        ambiguous.ViewModel.ReplaceSelectionFromGrid(
        [
            ambiguous.ViewModel.Items.Single(item => item.Id == ambiguous.CId),
            ambiguous.ViewModel.Items.Single(item => item.Id == ambiguous.BId)
        ]);
        AudioQueueSnapshot ambiguousBefore = ambiguousSession.GetState().Queue;
        await ambiguous.ViewModel.PlaySelectedAudioAfterCurrentCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), token);
        AssertQueueUnchanged(
            ambiguousBefore,
            ambiguousSession.GetState().Queue);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioBatchPlayNextAmbiguous),
            ambiguous.ViewModel.BatchAudioPlayNextStatusMessage);

        BatchPlayNextFixture conflict = await CreateBatchPlayNextFixtureAsync(
            "play-next-conflict",
            token,
            conflictC: true);
        await using AudioPlaybackSession conflictSession = conflict.Session;
        conflict.ViewModel.ReplaceSelectionFromGrid(
        [
            conflict.ViewModel.Items.Single(item => item.Id == conflict.CId),
            conflict.ViewModel.Items.Single(item => item.Id == conflict.BId)
        ]);
        AudioQueueSnapshot conflictBefore = conflictSession.GetState().Queue;
        await conflict.ViewModel.PlaySelectedAudioAfterCurrentCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), token);
        AssertQueueUnchanged(
            conflictBefore,
            conflictSession.GetState().Queue);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioBatchPlayNextConflict),
            conflict.ViewModel.BatchAudioPlayNextStatusMessage);

        BatchPlayNextFixture full = await CreateBatchPlayNextFixtureAsync(
            "play-next-full",
            token,
            fillerCount: 509);
        await using AudioPlaybackSession fullSession = full.Session;
        full.ViewModel.ReplaceSelectionFromGrid(
        [
            full.ViewModel.Items.Single(item => item.Id == full.CId),
            full.ViewModel.Items.Single(item => item.Id == full.BId)
        ]);
        AudioQueueSnapshot fullBefore = fullSession.GetState().Queue;
        long fullRevision = fullSession.GetState().QueueRevision;
        await full.ViewModel.PlaySelectedAudioAfterCurrentCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal(fullRevision, fullSession.GetState().QueueRevision);
        AssertQueueUnchanged(
            fullBefore,
            fullSession.GetState().Queue);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.AudioBatchPlayNextQueueFull),
            full.ViewModel.BatchAudioPlayNextStatusMessage);
    }

    [Fact]
    public async Task Library_batch_play_next_same_count_selection_change_before_commit_cancels_without_status()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        BatchPlayNextFixture fixture = await CreateBatchPlayNextFixtureAsync(
            "play-next-stale-selection",
            token,
            blockingStore: true);
        await using AudioPlaybackSession session = fixture.Session;
        BlockingAudioQueueProgressStore store = Assert.IsType<
            BlockingAudioQueueProgressStore>(fixture.Store);
        LibraryViewModel viewModel = fixture.ViewModel;
        LibraryCardViewModel a = viewModel.Items.Single(
            item => item.Id == fixture.AId);
        LibraryCardViewModel b = viewModel.Items.Single(
            item => item.Id == fixture.BId);
        LibraryCardViewModel c = viewModel.Items.Single(
            item => item.Id == fixture.CId);
        viewModel.ReplaceSelectionFromGrid([b, c]);

        Task restoring = session.RestoreAsync(fixture.Snapshot, token);
        await store.SaveStarted.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        Task placing = viewModel.PlaySelectedAudioAfterCurrentCommand
            .ExecuteAsync(null);
        await WaitUntilAsync(() => fixture.Audio.IsBusy, token)
            .WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.False(
            viewModel.PlaySelectedAudioAfterCurrentCommand.CanExecute(null));
        viewModel.ReplaceSelectionFromGrid([c, a]);
        Assert.Equal(
            [fixture.CId, fixture.AId],
            viewModel.Selection.SelectedIds);

        store.ReleaseSave();
        await restoring.WaitAsync(TimeSpan.FromSeconds(5), token);
        await placing.WaitAsync(TimeSpan.FromSeconds(5), token);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            [fixture.BEntryId, fixture.AEntryId, fixture.DEntryId],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(fixture.AEntryId, state.Queue.CurrentEntryId);
        Assert.Equal(string.Empty, viewModel.BatchAudioPlayNextStatusMessage);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.BatchAudioPlayNextStatusVisibility);
        Assert.True(viewModel.CanPlaySelectedAudioAfterCurrent);
    }

    [Fact]
    public async Task Library_batch_play_next_stop_after_acceptance_does_not_publish_late_status()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        BatchPlayNextFixture fixture = await CreateBatchPlayNextFixtureAsync(
            "play-next-stale-stop",
            token,
            blockingStore: true);
        await using AudioPlaybackSession session = fixture.Session;
        BlockingAudioQueueProgressStore store = Assert.IsType<
            BlockingAudioQueueProgressStore>(fixture.Store);
        LibraryViewModel viewModel = fixture.ViewModel;
        viewModel.ReplaceSelectionFromGrid(
        [
            viewModel.Items.Single(item => item.Id == fixture.BId),
            viewModel.Items.Single(item => item.Id == fixture.CId)
        ]);

        Task placing = viewModel.PlaySelectedAudioAfterCurrentCommand
            .ExecuteAsync(null);
        await store.SaveStarted.WaitAsync(
            TimeSpan.FromSeconds(5),
            token);
        Assert.False(viewModel.CanAppendSelectedAudioToQueue);
        Assert.False(
            viewModel.AppendSelectedAudioToQueueCommand.CanExecute(null));
        await viewModel.StopAutomaticRefreshAsync();
        store.ReleaseSave();
        await placing.WaitAsync(TimeSpan.FromSeconds(5), token);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            [fixture.AEntryId, fixture.CId, fixture.BEntryId, fixture.DEntryId],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(fixture.AEntryId, state.Queue.CurrentEntryId);
        Assert.Equal(string.Empty, viewModel.BatchAudioPlayNextStatusMessage);
        Assert.False(viewModel.CanPlaySelectedAudioAfterCurrent);
        Assert.False(
            viewModel.PlaySelectedAudioAfterCurrentCommand.CanExecute(null));
    }

    [Fact]
    public async Task HasSavedPosition_filter_accepts_reading_progress_refresh()
    {
        var filter = new LibraryFilterViewModel(
            new EmptyTaxonomySearchService(),
            UiStringTestData.Library());
        filter.SetAppliedQuery(LibraryQuery.Default with
        {
            ReadingProgress =
                LibraryReadingProgressFilter.HasSavedPosition
        });
        LibraryViewModel viewModel = CreateViewModel(
            new RecordingLibraryQueryService(),
            filter: filter);

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.CanAttemptReadingProgressRefresh);
        Assert.True(viewModel.NotifyReadingProgressCommitted() > 0);
    }

    [Fact]
    public void Row_accessible_name_includes_actual_file_name_and_media_kind()
    {
        var card = new LibraryCardViewModel(
            new LibraryAssetDto(
                Guid.Parse("44444444-4444-4444-4444-444444444444"),
                "photo.jpg",
                "photo.jpg",
                MediaKind.Image,
                DateTimeOffset.Parse("2026-08-22T10:00:00Z")),
            UiStringTestData.Library());

        Assert.Equal("正式文件 photo.jpg，实际文件 photo.jpg，图片", card.AccessibleName);
        Assert.Equal("图片", card.MediaKindText);
    }

    [Fact]
    public async Task Non_active_selection_uses_metadata_only_without_thumbnail_or_details()
    {
        Guid assetId =
            Guid.Parse("77777777-7777-7777-7777-777777777777");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            assetId,
            "archived.jpg",
            "已归档资料",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
            MetadataVersion: 7,
            Availability: null,
            LifecycleVersion: 4,
            LifecycleState: LibraryLifecycleState.Archived));
        var filter = new LibraryFilterViewModel(
            new EmptyTaxonomySearchService(),
            UiStringTestData.Library());
        filter.SetAppliedQuery(LibraryQuery.Create(
            null,
            LibraryMediaFilter.All,
            [],
            null,
            [],
            false,
            false,
            false,
            LibraryDisplayNameFilter.All,
            LibrarySortField.CreatedAt,
            LibrarySortDirection.Descending,
            LibraryLifecycleState.Archived));
        var thumbnails = new CountingThumbnailPresentationLoader();
        var preview = new CountingPreviewResolver();
        var metadata = new RecordingMetadataGateway();
        var lifecycle = new RecordingLibraryLifecycleService();
        var dialog = new RecordingLibraryLifecycleActionDialogService();
        var audio = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library());
        var audioCard = new LibraryAssetDto(
            Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
            "track.flac",
            "Track",
            MediaKind.Audio,
            DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
            MetadataVersion: 2,
            LifecycleVersion: 1,
            LifecycleState: LibraryLifecycleState.Active);
        audio.UpdateLibrarySelection(
            new LibraryAssetDetailsDto(
                audioCard,
                new MetadataDocument(
                    new MetadataOwner(
                        MetadataOwnerKind.MediaAsset,
                        audioCard.Id),
                    audioCard.DisplayName,
                    [],
                    null,
                    [],
                    audioCard.MetadataVersion),
                3,
                new string('B', 64)),
            [audioCard]);
        Assert.True(audio.HasSelectedTrack);
        LibraryViewModel viewModel = CreateViewModel(
            library,
            filter: filter,
            preview: preview,
            metadataService: metadata,
            thumbnailLoader: thumbnails,
            lifecycle: lifecycle,
            lifecycleDialog: dialog,
            audioPlayer: audio);

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        LibraryCardViewModel row = Assert.Single(viewModel.Items);
        Assert.Equal(0, thumbnails.CallCount);
        Assert.Equal(0, preview.CallCount);
        Assert.False(audio.HasSelectedTrack);
        Assert.False(audio.HasCurrentTrack);
        Assert.Equal(0, library.GetDetailsCallCount);
        Assert.Equal("已归档", row.AvailabilityText);

        await viewModel.SelectAsync(
            row,
            TestContext.Current.CancellationToken);

        Assert.Equal(1, library.MetadataOnlyCallCount);
        Assert.Equal(0, library.GetDetailsCallCount);
        Assert.True(viewModel.Inspector.IsMetadataOnly);
        Assert.Null(viewModel.Inspector.Preview);
        Assert.Equal(0, metadata.LoadCallCount);
        Assert.Equal(0, preview.CallCount);
        Assert.False(audio.HasSelectedTrack);
        Assert.False(audio.HasCurrentTrack);

        Assert.False(viewModel.ArchiveSelectedCommand.CanExecute(null));
        Assert.True(viewModel.RemoveSelectedCommand.CanExecute(null));
        Assert.True(viewModel.RestoreSelectedCommand.CanExecute(null));
        await viewModel.RestoreSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, lifecycle.PreviewCallCount);
        Assert.Equal(1, lifecycle.CommitCallCount);
        Assert.Equal(0, thumbnails.CallCount);
        Assert.Equal(0, preview.CallCount);
        Assert.False(audio.HasSelectedTrack);
        Assert.False(audio.HasCurrentTrack);
        Assert.Contains(
            "恢复已完成",
            viewModel.StatusMessage,
            StringComparison.Ordinal);

        await viewModel.RemoveSelectedCommand.ExecuteAsync(null);

        Assert.Equal(LibraryLifecycleAction.Remove, dialog.LastAction);
        Assert.Equal(2, lifecycle.PreviewCallCount);
        Assert.Equal(2, lifecycle.CommitCallCount);
        Assert.Contains(
            "从文件库移除已完成",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Active_archive_freezes_preview_and_commits_after_confirmation()
    {
        Guid assetId =
            Guid.Parse("14141414-1414-1414-1414-141414141414");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            assetId,
            "active.jpg",
            "使用中资料",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
            MetadataVersion: 9,
            LifecycleVersion: 6,
            LifecycleState: LibraryLifecycleState.Active));
        int closeCalls = 0;
        int closeCallsAtPreview = 0;
        var lifecycle = new RecordingLibraryLifecycleService
        {
            CurrentState = LibraryLifecycleState.Active,
            OnPreview = () => closeCallsAtPreview = closeCalls
        };
        int previewCallsAtConfirmation = 0;
        int commitCallsAtConfirmation = 0;
        int scopeCallsAtConfirmation = 0;
        var dialog = new RecordingLibraryLifecycleActionDialogService
        {
            OnConfirm = () =>
            {
                scopeCallsAtConfirmation =
                    lifecycle.ScopeCallCount;
                previewCallsAtConfirmation =
                    lifecycle.PreviewCallCount;
                commitCallsAtConfirmation =
                    lifecycle.CommitCallCount;
            }
        };
        LibraryViewModel viewModel = CreateViewModel(
            library,
            lifecycle: lifecycle,
            lifecycleDialog: dialog);
        viewModel.SetDetailPreviewShutdown((_, _, _) =>
        {
            closeCalls++;
            return Task.FromResult(true);
        });

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.ArchiveSelectedCommand.CanExecute(null));
        Assert.True(viewModel.RemoveSelectedCommand.CanExecute(null));
        Assert.False(viewModel.RestoreSelectedCommand.CanExecute(null));

        await viewModel.ArchiveSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, closeCalls);
        Assert.Equal(1, closeCallsAtPreview);
        Assert.Equal(1, previewCallsAtConfirmation);
        Assert.Equal(0, commitCallsAtConfirmation);
        Assert.Equal(1, scopeCallsAtConfirmation);
        Assert.Equal(1, lifecycle.ScopeCallCount);
        Assert.Equal(LibraryLifecycleAction.Archive, dialog.LastAction);
        Assert.Same(lifecycle.LastPreview, dialog.ShownPreview);
        Assert.Equal(assetId, lifecycle.LastRequest?.AssetId);
        Assert.Equal(9, lifecycle.LastRequest?.ExpectedMetadataVersion);
        Assert.Equal(6, lifecycle.LastRequest?.ExpectedLifecycleVersion);
        Assert.Equal(
            LibraryLifecycleState.Active,
            lifecycle.LastPreview?.FromState);
        Assert.Equal(
            LibraryLifecycleState.Archived,
            lifecycle.LastPreview?.TargetState);
        Assert.Equal(1, lifecycle.PreviewCallCount);
        Assert.Equal(1, lifecycle.CommitCallCount);
        Assert.Contains(
            "归档已完成",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Active_archive_keeps_open_comic_for_lifecycle_reader_blocker()
    {
        Guid assetId =
            Guid.Parse("15151515-1515-1515-1515-151515151515");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            assetId,
            "open-comic.cbz",
            "Open comic",
            MediaKind.Comic,
            DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
            MetadataVersion: 4,
            LifecycleVersion: 2,
            LifecycleState: LibraryLifecycleState.Active));
        var lifecycle = new RecordingLibraryLifecycleService
        {
            CurrentState = LibraryLifecycleState.Active,
            ReaderUseHeld = true
        };
        var readerReset = new RecordingComicReaderReset();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            lifecycle: lifecycle,
            comicReaderReset: readerReset.ResetAsync);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.ArchiveSelectedCommand.CanExecute(null));
        await viewModel.ArchiveSelectedCommand.ExecuteAsync(null);

        Assert.Equal(0, readerReset.CallCount);
        Assert.Equal(1, lifecycle.PreviewCallCount);
        Assert.Equal(0, lifecycle.CommitCallCount);
        Assert.Equal(assetId, viewModel.Inspector.AssetId);
        Assert.Equal(MediaKind.Comic, viewModel.Inspector.MediaKind);
        Assert.Contains(
            LibraryLifecycleCode.ActiveWork,
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelled_archive_does_not_commit_the_frozen_preview()
    {
        Guid assetId =
            Guid.Parse("16161616-1616-1616-1616-161616161616");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            assetId,
            "active.jpg",
            "使用中资料",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
            MetadataVersion: 2,
            LifecycleVersion: 3,
            LifecycleState: LibraryLifecycleState.Active));
        var lifecycle = new RecordingLibraryLifecycleService
        {
            CurrentState = LibraryLifecycleState.Active
        };
        var dialog =
            new RecordingLibraryLifecycleActionDialogService(
                confirmed: false);
        LibraryViewModel viewModel = CreateViewModel(
            library,
            lifecycle: lifecycle,
            lifecycleDialog: dialog);
        viewModel.SetDetailPreviewShutdown(
            (_, _, _) => Task.FromResult(true));

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        await viewModel.ArchiveSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, lifecycle.PreviewCallCount);
        Assert.Equal(0, lifecycle.CommitCallCount);
        Assert.Equal(1, dialog.ConfirmCallCount);
        Assert.Contains(
            "归档已取消",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_asset_in_the_preview_never_reaches_confirmation_or_commit()
    {
        var library = new RecordingLibraryQueryService();
        var asset = new LibraryAssetDto(
            Guid.NewGuid(), "same.jpg", "Same name", MediaKind.Image,
            DateTimeOffset.UnixEpoch, MetadataVersion: 2, LifecycleVersion: 3,
            LifecycleState: LibraryLifecycleState.Active);
        library.Result.Clear();
        library.Result.Add(asset);
        library.Result.Add(asset with { Id = Guid.NewGuid() });
        var lifecycle = new RecordingLibraryLifecycleService
        {
            CurrentState = LibraryLifecycleState.Active,
            PreviewAssetOverride = library.Result[1].Id
        };
        var dialog = new RecordingLibraryLifecycleActionDialogService();
        LibraryViewModel viewModel = CreateViewModel(
            library, lifecycle: lifecycle, lifecycleDialog: dialog);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            viewModel.Items.Single(row => row.Id == asset.Id),
            TestContext.Current.CancellationToken);

        await viewModel.ArchiveSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, lifecycle.PreviewCallCount);
        Assert.Equal(0, dialog.ConfirmCallCount);
        Assert.Equal(0, lifecycle.CommitCallCount);
    }

    [Theory]
    [InlineData("12345678-8888-8888-8888-888888888888")]
    [InlineData("88888888-8888-8888-8888-888888888888")]
    public async Task Same_asset_from_another_host_scope_never_reaches_confirmation_or_commit(
        string previewSpaceId)
    {
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            Guid.NewGuid(), "same.jpg", "Same name", MediaKind.Image,
            DateTimeOffset.UnixEpoch, MetadataVersion: 2, LifecycleVersion: 3,
            LifecycleState: LibraryLifecycleState.Active));
        var lifecycle = new RecordingLibraryLifecycleService
        {
            CurrentState = LibraryLifecycleState.Active
        };
        lifecycle.PreviewScopeOverride = new LibraryLifecycleHostScope(
            lifecycle.Scope.IdentityState,
            new SpaceId(Guid.Parse(previewSpaceId)),
            lifecycle.Scope.SessionEpoch);
        var dialog = new RecordingLibraryLifecycleActionDialogService();
        LibraryViewModel viewModel = CreateViewModel(
            library, lifecycle: lifecycle, lifecycleDialog: dialog);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items), TestContext.Current.CancellationToken);

        await viewModel.ArchiveSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, lifecycle.PreviewCallCount);
        Assert.Equal(library.Result[0].Id, lifecycle.LastPreview?.Binding.AssetId);
        Assert.Equal(0, dialog.ConfirmCallCount);
        Assert.Equal(0, lifecycle.CommitCallCount);
    }

    [Fact]
    public async Task Cancelled_retry_clears_previous_receipt_and_detail_preview()
    {
        Guid assetId =
            Guid.Parse("17171717-1717-1717-1717-171717171717");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            assetId,
            "active.jpg",
            "使用中资料",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
            MetadataVersion: 2,
            LifecycleVersion: 3,
            LifecycleState: LibraryLifecycleState.Active));
        var otherId = Guid.Parse(
            "18181818-1818-1818-1818-181818181818");
        library.Result.Add(new LibraryAssetDto(
            otherId,
            "other.jpg",
            "另一资料",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-23T10:00:00Z"),
            MetadataVersion: 4,
            LifecycleVersion: 1,
            LifecycleState: LibraryLifecycleState.Active));
        const string warningCode =
            "library.lifecycle.cleanup_unknown";
        var lifecycle = new RecordingLibraryLifecycleService
        {
            CurrentState = LibraryLifecycleState.Active,
            CommitIssueCodes = [warningCode]
        };
        var dialog = new RecordingLibraryLifecycleActionDialogService();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            lifecycle: lifecycle,
            lifecycleDialog: dialog);
        viewModel.SetDetailPreviewShutdown(
            (_, _, _) => Task.FromResult(true));

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            viewModel.Items.Single(item => item.Card.Id == otherId),
            TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            viewModel.Items.Single(item => item.Card.Id == assetId),
            TestContext.Current.CancellationToken);
        await viewModel.ArchiveSelectedCommand.ExecuteAsync(null);

        Assert.NotNull(viewModel.LastLifecycleOperationId);
        Assert.Contains(warningCode, viewModel.LastLifecycleWarnings);
        Assert.Null(viewModel.Inspector.Preview);

        await viewModel.SelectAsync(
            viewModel.Items.Single(item => item.Card.Id == otherId),
            TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            viewModel.Items.Single(item => item.Card.Id == assetId),
            TestContext.Current.CancellationToken);
        Assert.NotNull(viewModel.Inspector.Preview);
        dialog.Confirmed = false;

        await viewModel.ArchiveSelectedCommand.ExecuteAsync(null);

        Assert.Equal(2, lifecycle.PreviewCallCount);
        Assert.Equal(1, lifecycle.CommitCallCount);
        Assert.Null(viewModel.LastLifecycleOperationId);
        Assert.Empty(viewModel.LastLifecycleWarnings);
        Assert.Null(viewModel.Inspector.Preview);
        Assert.Contains(
            "归档已取消",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delayed_scope_does_not_stop_same_id_reselection_preview()
    {
        Guid firstId =
            Guid.Parse("22222222-2222-2222-2222-222222222222");
        Guid secondId =
            Guid.Parse("24242424-2424-2424-2424-242424242424");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            firstId,
            "first.jpg",
            "第一项",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
            MetadataVersion: 2,
            LifecycleVersion: 3,
            LifecycleState: LibraryLifecycleState.Active));
        library.Result.Add(new LibraryAssetDto(
            secondId,
            "second.jpg",
            "第二项",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-23T10:00:00Z"),
            MetadataVersion: 4,
            LifecycleVersion: 5,
            LifecycleState: LibraryLifecycleState.Active));
        var scopeStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var scopeCompletion =
            new TaskCompletionSource<LibraryLifecycleHostScope>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var lifecycle = new RecordingLibraryLifecycleService
        {
            CurrentState = LibraryLifecycleState.Active,
            ScopeStarted = scopeStarted,
            ScopeCompletion = scopeCompletion
        };
        var dialog = new RecordingLibraryLifecycleActionDialogService();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            lifecycle: lifecycle,
            lifecycleDialog: dialog);
        int closeCalls = 0;
        viewModel.SetDetailPreviewShutdown((_, _, _) =>
        {
            closeCalls++;
            return Task.FromResult(true);
        });

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            viewModel.Items[0],
            TestContext.Current.CancellationToken);

        Task action = viewModel.ArchiveSelectedCommand.ExecuteAsync(null);
        await scopeStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            viewModel.Items[1],
            TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            viewModel.Items[0],
            TestContext.Current.CancellationToken);

        scopeCompletion.TrySetResult(lifecycle.Scope);
        await action.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(firstId, viewModel.SelectedItem?.Id);
        Assert.Equal(0, closeCalls);
        Assert.Equal(0, lifecycle.PreviewCallCount);
        Assert.Equal(0, lifecycle.CommitCallCount);
        Assert.Equal(0, dialog.ConfirmCallCount);
        Assert.Equal(firstId, viewModel.Inspector.AssetId);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.LibraryLifecycleBindingChanged),
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Delayed_scope_does_not_stop_different_selection_preview()
    {
        Guid firstId =
            Guid.Parse("26262626-2626-2626-2626-262626262626");
        Guid secondId =
            Guid.Parse("28282828-2828-2828-2828-282828282828");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            firstId,
            "first.jpg",
            "第一项",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
            MetadataVersion: 2,
            LifecycleVersion: 3,
            LifecycleState: LibraryLifecycleState.Active));
        library.Result.Add(new LibraryAssetDto(
            secondId,
            "second.jpg",
            "第二项",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-23T10:00:00Z"),
            MetadataVersion: 4,
            LifecycleVersion: 5,
            LifecycleState: LibraryLifecycleState.Active));
        var scopeStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var scopeCompletion =
            new TaskCompletionSource<LibraryLifecycleHostScope>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var lifecycle = new RecordingLibraryLifecycleService
        {
            CurrentState = LibraryLifecycleState.Active,
            ScopeStarted = scopeStarted,
            ScopeCompletion = scopeCompletion
        };
        var dialog = new RecordingLibraryLifecycleActionDialogService();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            lifecycle: lifecycle,
            lifecycleDialog: dialog);
        int closeCalls = 0;
        viewModel.SetDetailPreviewShutdown((_, _, _) =>
        {
            closeCalls++;
            return Task.FromResult(true);
        });

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            viewModel.Items[0],
            TestContext.Current.CancellationToken);

        Task action = viewModel.ArchiveSelectedCommand.ExecuteAsync(null);
        await scopeStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            viewModel.Items[1],
            TestContext.Current.CancellationToken);

        scopeCompletion.TrySetResult(lifecycle.Scope);
        await action.WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(secondId, viewModel.SelectedItem?.Id);
        Assert.Equal(secondId, viewModel.Inspector.AssetId);
        Assert.Equal(0, closeCalls);
        Assert.Equal(0, lifecycle.PreviewCallCount);
        Assert.Equal(0, lifecycle.CommitCallCount);
        Assert.Equal(0, dialog.ConfirmCallCount);
        Assert.Equal(
            UiStringTestData.Library().Get(
                UiTextKey.LibraryLifecycleBindingChanged),
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Blocked_lifecycle_commit_is_not_reported_as_success()
    {
        Guid assetId =
            Guid.Parse("18181818-1818-1818-1818-181818181818");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            assetId,
            "active.jpg",
            "使用中资料",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
            MetadataVersion: 2,
            LifecycleVersion: 3,
            LifecycleState: LibraryLifecycleState.Active));
        var lifecycle = new RecordingLibraryLifecycleService
        {
            CurrentState = LibraryLifecycleState.Active,
            CommitResultOverride = new LibraryLifecycleResult(
                LibraryLifecycleStatus.Blocked,
                null,
                null,
                [new LibraryLifecycleIssue(
                    LibraryLifecycleCode.ActiveWork)])
        };
        LibraryViewModel viewModel = CreateViewModel(
            library,
            lifecycle: lifecycle);
        viewModel.SetDetailPreviewShutdown(
            (_, _, _) => Task.FromResult(true));

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);
        int searchesBeforeCommit = library.SearchCallCount;

        await viewModel.ArchiveSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, lifecycle.CommitCallCount);
        Assert.Equal(searchesBeforeCommit, library.SearchCallCount);
        Assert.Equal(
            LibraryLifecycleState.Active,
            Assert.Single(viewModel.Items).Card.LifecycleState);
        Assert.Contains(
            "归档未提交",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            LibraryLifecycleCode.ActiveWork,
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Committed_cleanup_warning_survives_refresh_failure()
    {
        Guid assetId =
            Guid.Parse("30303030-3030-3030-3030-303030303030");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            assetId,
            "active.jpg",
            "使用中资料",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
            MetadataVersion: 2,
            LifecycleVersion: 3,
            LifecycleState: LibraryLifecycleState.Active));
        const string warningCode =
            "library.lifecycle.cleanup_unknown";
        var lifecycle = new RecordingLibraryLifecycleService
        {
            CurrentState = LibraryLifecycleState.Active,
            CommitIssueCodes = [warningCode],
            OnCommit = () => library.SearchException =
                new IOException("forced refresh failure")
        };
        LibraryViewModel viewModel = CreateViewModel(
            library,
            lifecycle: lifecycle);
        viewModel.SetDetailPreviewShutdown(
            (_, _, _) => Task.FromResult(true));

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        await viewModel.ArchiveSelectedCommand.ExecuteAsync(null);

        Assert.Equal(1, lifecycle.CommitCallCount);
        Assert.NotNull(viewModel.LastLifecycleOperationId);
        Assert.Contains(
            warningCode,
            viewModel.LastLifecycleWarnings);
        Assert.Contains(
            "列表刷新失败",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            warningCode,
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Committed_cleanup_warning_survives_refresh_cancellation()
    {
        Guid assetId =
            Guid.Parse("32323232-3232-3232-3232-323232323232");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            assetId,
            "active.jpg",
            "使用中资料",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
            MetadataVersion: 2,
            LifecycleVersion: 3,
            LifecycleState: LibraryLifecycleState.Active));
        const string warningCode =
            "library.lifecycle.cleanup_unknown";
        LibraryViewModel? viewModel = null;
        var lifecycle = new RecordingLibraryLifecycleService
        {
            CurrentState = LibraryLifecycleState.Active,
            CommitIssueCodes = [warningCode],
            OnCommit = () =>
                viewModel!.ArchiveSelectedCommand.Cancel()
        };
        viewModel = CreateViewModel(
            library,
            lifecycle: lifecycle);
        viewModel.SetDetailPreviewShutdown(
            (_, _, _) => Task.FromResult(true));

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        await viewModel.ArchiveSelectedCommand.ExecuteAsync(null);

        Assert.NotNull(viewModel.LastLifecycleOperationId);
        Assert.Contains(
            warningCode,
            viewModel.LastLifecycleWarnings);
        Assert.Contains(
            "列表刷新已取消",
            viewModel.StatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            warningCode,
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Committed_exception_retains_operation_and_cleanup_warning()
    {
        Guid assetId =
            Guid.Parse("34343434-3434-3434-3434-343434343434");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            assetId,
            "active.jpg",
            "使用中资料",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
            MetadataVersion: 2,
            LifecycleVersion: 3,
            LifecycleState: LibraryLifecycleState.Active));
        var lifecycle = new RecordingLibraryLifecycleService
        {
            CurrentState = LibraryLifecycleState.Active,
            ThrowCommittedException = true
        };
        LibraryViewModel viewModel = CreateViewModel(
            library,
            lifecycle: lifecycle);
        viewModel.SetDetailPreviewShutdown(
            (_, _, _) => Task.FromResult(true));

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        await viewModel.ArchiveSelectedCommand.ExecuteAsync(null);

        Assert.Equal(
            lifecycle.LastRequest?.OperationId,
            viewModel.LastLifecycleOperationId);
        Assert.Contains(
            LibraryLifecycleCode.StoreFailed,
            viewModel.LastLifecycleWarnings);
        Assert.Contains(
            viewModel.LastLifecycleWarnings,
            warning => warning.StartsWith(
                "cleanup:IOException:",
                StringComparison.Ordinal));
        Assert.Contains(
            LibraryLifecycleCode.StoreFailed,
            viewModel.StatusMessage,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Removed_item_exposes_only_restore()
    {
        Guid assetId =
            Guid.Parse("20202020-2020-2020-2020-202020202020");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            assetId,
            "removed.jpg",
            "已移除资料",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
            MetadataVersion: 2,
            LifecycleVersion: 4,
            LifecycleState: LibraryLifecycleState.Removed));
        var filter = new LibraryFilterViewModel(
            new EmptyTaxonomySearchService(),
            UiStringTestData.Library());
        filter.SetAppliedQuery(LibraryQuery.Create(
            null,
            LibraryMediaFilter.All,
            [],
            null,
            [],
            false,
            false,
            false,
            LibraryDisplayNameFilter.All,
            LibrarySortField.CreatedAt,
            LibrarySortDirection.Descending,
            LibraryLifecycleState.Removed));
        LibraryViewModel viewModel = CreateViewModel(
            library,
            filter: filter,
            lifecycle: new RecordingLibraryLifecycleService
            {
                CurrentState = LibraryLifecycleState.Removed
            });

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            Assert.Single(viewModel.Items),
            TestContext.Current.CancellationToken);

        Assert.False(viewModel.ArchiveSelectedCommand.CanExecute(null));
        Assert.False(viewModel.RemoveSelectedCommand.CanExecute(null));
        Assert.True(viewModel.RestoreSelectedCommand.CanExecute(null));
    }

    [Fact]
    public void Row_raises_property_changed_when_display_name_or_media_kind_changes()
    {
        var card = new LibraryCardViewModel(
            new LibraryAssetDto(
                Guid.Parse("44444444-4444-4444-4444-444444444444"),
                "photo.jpg",
                "photo.jpg",
                MediaKind.Image,
                DateTimeOffset.Parse("2026-08-22T10:00:00Z")),
            UiStringTestData.Library());
        List<string?> changed = [];
        card.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        card.Update(card.Card with
        {
            DisplayName = "杭州夜景",
            MediaKind = MediaKind.Video,
        });

        Assert.Contains(nameof(LibraryCardViewModel.DisplayName), changed);
        Assert.Contains(nameof(LibraryCardViewModel.MediaKindText), changed);
        Assert.Contains(nameof(LibraryCardViewModel.AccessibleName), changed);
        Assert.Equal("正式文件 杭州夜景，实际文件 photo.jpg，视频", card.AccessibleName);
    }

    [Fact]
    public void Row_notifies_when_accessibility_reason_changes()
    {
        var card = new LibraryCardViewModel(
            new LibraryAssetDto(
                Guid.Parse("44444444-4444-4444-4444-444444444444"),
                "photo.jpg",
                "photo.jpg",
                MediaKind.Image,
                DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
                Availability: LibraryAssetAvailability.Available),
            UiStringTestData.Library());
        List<string?> changed = [];
        card.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        card.Update(card.Card with
        {
            Availability = LibraryAssetAvailability.RootMissing
        });

        Assert.Contains(nameof(LibraryCardViewModel.Availability), changed);
        Assert.Contains(nameof(LibraryCardViewModel.AvailabilityText), changed);
        Assert.Contains(nameof(LibraryCardViewModel.IsAvailabilityWarning), changed);
        Assert.Equal("文件库目录不可用", card.AvailabilityText);
    }

    [Theory]
    [InlineData(
        LibraryAssetAvailability.RootMissing,
        "文件库目录不可用")]
    [InlineData(
        LibraryAssetAvailability.AccessDenied,
        "无访问权限")]
    [InlineData(
        LibraryAssetAvailability.IoUnavailable,
        "暂时无法检查")]
    public void Non_confirmed_availability_remains_visible_with_a_reason(
        LibraryAssetAvailability availability,
        string expectedText)
    {
        var card = new LibraryCardViewModel(
            new LibraryAssetDto(
                Guid.Parse("44444444-4444-4444-4444-444444444444"),
                "photo.jpg",
                "photo.jpg",
                MediaKind.Image,
                DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
                Availability: availability),
            UiStringTestData.Library());

        Assert.Equal(expectedText, card.AvailabilityText);
        Assert.Contains(expectedText, card.AccessibleName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_records_have_independent_list_and_selection()
    {
        var library = new RecordingLibraryQueryService();
        var missing = new RecordingMissingRecordService();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            missingRecords: missing);

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibraryMissingRecordViewModel missingItem = Assert.Single(
            viewModel.MissingRecords.Items);
        viewModel.MissingRecords.SelectedItem = missingItem;

        Assert.Equal(2, viewModel.Items.Count);
        Assert.Equal(1, viewModel.MissingRecords.TotalCount);
        Assert.Empty(viewModel.Selection.SelectedIds);
        Assert.True(viewModel.RemoveMissingRecordCommand.CanExecute(null));
    }

    [Fact]
    public async Task Unchanged_refresh_reuses_items_without_replacing_the_grid()
    {
        var library = new RecordingLibraryQueryService();
        LibraryViewModel viewModel = CreateViewModel(library);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibraryCardViewModel[] before = viewModel.Items.ToArray();
        viewModel.ReplaceSelectionFromGrid([before[0]]);
        await viewModel.SelectAsync(
            before[0],
            TestContext.Current.CancellationToken);
        int detailsBefore = library.GetDetailsCallCount;
        int replacing = 0;
        int replaced = 0;
        viewModel.GridItemsReplacing += (_, _) => replacing++;
        viewModel.GridItemsReplaced += (_, _) => replaced++;

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.True(before.SequenceEqual(viewModel.Items));
        Assert.Same(before[0], viewModel.Selection.SingleSelectedItem);
        Assert.Equal(detailsBefore, library.GetDetailsCallCount);
        Assert.Equal(0, replacing);
        Assert.Equal(0, replaced);
        Assert.Equal(2, library.SearchCallCount);
        Assert.Equal("正式文件库页面内容无变化。", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Single_changed_card_updates_in_place_and_preserves_selection()
    {
        var library = new RecordingLibraryQueryService();
        LibraryViewModel viewModel = CreateViewModel(library);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibraryCardViewModel selected = viewModel.Items[0];
        LibraryCardViewModel untouched = viewModel.Items[1];
        viewModel.ReplaceSelectionFromGrid([selected]);
        await viewModel.SelectAsync(
            selected,
            TestContext.Current.CancellationToken);
        int replacing = 0;
        int replaced = 0;
        viewModel.GridItemsReplacing += (_, _) => replacing++;
        viewModel.GridItemsReplaced += (_, _) => replaced++;
        library.Result[0] = library.Result[0] with
        {
            DisplayName = "杭州夜景·改名"
        };

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Same(selected, viewModel.Items[0]);
        Assert.Same(untouched, viewModel.Items[1]);
        Assert.Same(selected, viewModel.Selection.SingleSelectedItem);
        Assert.Equal("杭州夜景·改名", selected.DisplayName);
        Assert.Equal(0, replacing);
        Assert.Equal(0, replaced);
    }

    [Fact]
    public async Task Multi_selection_reduced_to_one_loads_the_remaining_metadata()
    {
        var library = new RecordingLibraryQueryService();
        LibraryViewModel viewModel = CreateViewModel(library);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.ReplaceSelectionFromGrid(viewModel.Items.ToArray());
        LibraryCardViewModel remaining = viewModel.Items[0];
        Assert.True(viewModel.Selection.IsBatchSelection);

        library.Result.RemoveAt(1);
        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Same(remaining, viewModel.Selection.SingleSelectedItem);
        Assert.Equal(
            new MetadataOwner(MetadataOwnerKind.MediaAsset, remaining.Id),
            viewModel.Inspector.Metadata.Owner);
        Assert.Equal(
            remaining.DisplayName,
            viewModel.Inspector.Metadata.DisplayName);
    }

    [Fact]
    public async Task Selection_without_delayed_responses_loads_the_selected_owners_metadata()
    {
        var library = new RecordingLibraryQueryService();
        var metadata = new OwnerAwareLibraryMetadataGateway(library);
        LibraryViewModel viewModel = CreateViewModel(
            library,
            metadataService: metadata);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibraryCardViewModel first = viewModel.Items[0];
        LibraryCardViewModel second = viewModel.Items[1];
        viewModel.ReplaceSelectionFromGrid([first]);
        await viewModel.SelectAsync(first, TestContext.Current.CancellationToken);
        viewModel.ReplaceSelectionFromGrid([second]);
        await viewModel.SelectAsync(second, TestContext.Current.CancellationToken);

        Assert.Equal(
            new MetadataOwner(MetadataOwnerKind.MediaAsset, second.Id),
            viewModel.Inspector.Metadata.Owner);
        Assert.Equal(second.DisplayName, viewModel.Inspector.Metadata.DisplayName);
        Assert.Equal(second.Card.MetadataVersion, viewModel.Inspector.Metadata.CurrentVersion);
        Assert.Equal(
            new[] { first.Id, second.Id },
            metadata.LoadedDocuments.Select(document => document.Owner.Id));
        Assert.Equal(0, metadata.SaveCallCount);
    }

    [Fact]
    public async Task Stale_details_response_does_not_replace_a_newer_selection()
    {
        var library = new RecordingLibraryQueryService();
        var metadata = new OwnerAwareLibraryMetadataGateway(library);
        var notifier = new LibraryActivityNotifier();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            metadataService: metadata,
            notifier: notifier);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibraryCardViewModel first = viewModel.Items[0];
        LibraryCardViewModel second = viewModel.Items[1];
        viewModel.ReplaceSelectionFromGrid([first]);
        await viewModel.SelectAsync(
            first,
            TestContext.Current.CancellationToken);

        library.BlockNextDetails();
        notifier.Publish(LibraryActivityKind.TaxonomyChanged, []);
        await library.BlockedDetailsStarted.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        viewModel.ReplaceSelectionFromGrid([second]);
        await viewModel.SelectAsync(
            second,
            TestContext.Current.CancellationToken);
        // The new selection must already be correct before the old response is released.
        Assert.Equal(second.DisplayName, viewModel.Inspector.Metadata.DisplayName);
        Assert.Equal(second.Card.MetadataVersion, viewModel.Inspector.Metadata.CurrentVersion);
        Assert.Equal(second.Id, metadata.LoadedDocuments[^1].Owner.Id);
        library.ReleaseBlockedDetails();
        await Task.Delay(30, TestContext.Current.CancellationToken);

        Assert.Same(second, viewModel.Selection.SingleSelectedItem);
        Assert.Same(second, viewModel.SelectedItem);
        Assert.Equal(second.Id, viewModel.Inspector.AssetId);
        Assert.Equal(
            new MetadataOwner(MetadataOwnerKind.MediaAsset, second.Id),
            viewModel.Inspector.Metadata.Owner);
        Assert.Equal(second.DisplayName, viewModel.Inspector.Metadata.DisplayName);
        Assert.Equal(
            new[] { first.Id, second.Id },
            metadata.LoadedDocuments.Select(document => document.Owner.Id));
        Assert.Equal(0, metadata.SaveCallCount);
    }

    [Fact]
    public async Task Stale_null_details_response_does_not_reset_a_newer_selection()
    {
        var library = new RecordingLibraryQueryService();
        var metadata = new OwnerAwareLibraryMetadataGateway(library);
        var notifier = new LibraryActivityNotifier();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            metadataService: metadata,
            notifier: notifier);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibraryCardViewModel first = viewModel.Items[0];
        LibraryCardViewModel second = viewModel.Items[1];
        viewModel.ReplaceSelectionFromGrid([first]);
        await viewModel.SelectAsync(
            first,
            TestContext.Current.CancellationToken);

        library.BlockNextDetails();
        notifier.Publish(LibraryActivityKind.TaxonomyChanged, []);
        await library.BlockedDetailsStarted.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        viewModel.ReplaceSelectionFromGrid([second]);
        await viewModel.SelectAsync(
            second,
            TestContext.Current.CancellationToken);
        // The new selection must already be correct before the old response is released.
        Assert.Equal(second.DisplayName, viewModel.Inspector.Metadata.DisplayName);
        Assert.Equal(second.Card.MetadataVersion, viewModel.Inspector.Metadata.CurrentVersion);
        Assert.Equal(second.Id, metadata.LoadedDocuments[^1].Owner.Id);
        library.ReleaseBlockedDetails(returnNull: true);
        await Task.Delay(30, TestContext.Current.CancellationToken);

        Assert.Same(second, viewModel.Selection.SingleSelectedItem);
        Assert.Same(second, viewModel.SelectedItem);
        Assert.Equal(second.Id, viewModel.Inspector.AssetId);
        Assert.Equal(
            new MetadataOwner(MetadataOwnerKind.MediaAsset, second.Id),
            viewModel.Inspector.Metadata.Owner);
        Assert.Equal(second.DisplayName, viewModel.Inspector.Metadata.DisplayName);
        Assert.Equal(
            new[] { first.Id, second.Id },
            metadata.LoadedDocuments.Select(document => document.Owner.Id));
        Assert.Equal(0, metadata.SaveCallCount);
    }

    [Fact]
    public async Task Stale_audio_details_response_does_not_replace_selected_track_tags()
    {
        var library = new RecordingLibraryQueryService();
        Guid firstId =
            Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        Guid secondId =
            Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            firstId,
            "track-a.flac",
            "Track A",
            MediaKind.Audio,
            DateTimeOffset.Parse("2026-12-02T10:00:00Z"),
            11,
            LifecycleState: LibraryLifecycleState.Active));
        library.Result.Add(new LibraryAssetDto(
            secondId,
            "track-b.flac",
            "Track B",
            MediaKind.Audio,
            DateTimeOffset.Parse("2026-12-02T10:01:00Z"),
            12,
            LifecycleState: LibraryLifecycleState.Active));
        library.AudioMetadataByAssetId[firstId] = AudioTechnicalMetadata(
            albumArtist: "Album Artist A",
            track: "02/12",
            disc: "1/2",
            year: "2024");
        library.AudioMetadataByAssetId[secondId] = AudioTechnicalMetadata(
            albumArtist: "Album Artist B",
            track: "03/12",
            disc: "2/2",
            year: "2025");
        var audio = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library());
        LibraryViewModel viewModel = CreateViewModel(
            library,
            audioPlayer: audio);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibraryCardViewModel first = viewModel.Items[0];
        LibraryCardViewModel second = viewModel.Items[1];

        library.BlockNextDetails();
        viewModel.ReplaceSelectionFromGrid([first]);
        Task staleSelection = viewModel.SelectAsync(
            first,
            TestContext.Current.CancellationToken);
        await library.BlockedDetailsStarted.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        viewModel.ReplaceSelectionFromGrid([second]);
        await viewModel.SelectAsync(
            second,
            TestContext.Current.CancellationToken);
        Assert.Equal("Album Artist B", audio.SelectedAlbumArtist);
        Assert.Equal("03/12", audio.SelectedTrackNumber);
        Assert.Equal("2/2", audio.SelectedDiscNumber);
        Assert.Equal("2025", audio.SelectedYear);

        library.ReleaseBlockedDetails();
        await staleSelection.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        Assert.Same(second, viewModel.Selection.SingleSelectedItem);
        Assert.Equal("Album Artist B", audio.SelectedAlbumArtist);
        Assert.Equal("03/12", audio.SelectedTrackNumber);
        Assert.Equal("2/2", audio.SelectedDiscNumber);
        Assert.Equal("2025", audio.SelectedYear);
    }

    [Fact]
    public async Task Returning_to_the_same_id_does_not_accept_an_older_details_response()
    {
        var library = new RecordingLibraryQueryService();
        var metadata = new OwnerAwareLibraryMetadataGateway(library);
        var notifier = new LibraryActivityNotifier();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            metadataService: metadata,
            notifier: notifier);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibraryCardViewModel first = viewModel.Items[0];
        LibraryCardViewModel second = viewModel.Items[1];
        viewModel.ReplaceSelectionFromGrid([first]);
        await viewModel.SelectAsync(
            first,
            TestContext.Current.CancellationToken);

        library.BlockNextDetails();
        notifier.Publish(LibraryActivityKind.TaxonomyChanged, []);
        await library.BlockedDetailsStarted.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        viewModel.ReplaceSelectionFromGrid([second]);
        await viewModel.SelectAsync(
            second,
            TestContext.Current.CancellationToken);
        library.Result[0] = library.Result[0] with
        {
            DisplayName = "first refreshed",
            MetadataVersion = library.Result[0].MetadataVersion + 1
        };
        viewModel.ReplaceSelectionFromGrid([first]);
        await viewModel.SelectAsync(
            first,
            TestContext.Current.CancellationToken);
        // The new selection must already be correct before the old response is released.
        Assert.Equal("first refreshed", viewModel.Inspector.Metadata.DisplayName);
        Assert.Equal(library.Result[0].MetadataVersion, viewModel.Inspector.Metadata.CurrentVersion);
        Assert.Equal(first.Id, metadata.LoadedDocuments[^1].Owner.Id);
        library.ReleaseBlockedDetails();
        await Task.Delay(30, TestContext.Current.CancellationToken);

        Assert.Same(first, viewModel.Selection.SingleSelectedItem);
        Assert.Equal(first.Id, viewModel.Inspector.AssetId);
        Assert.Equal("first refreshed", viewModel.Inspector.Metadata.DisplayName);
        Assert.Equal(
            new[] { first.Id, second.Id, first.Id },
            metadata.LoadedDocuments.Select(document => document.Owner.Id));
        Assert.Equal(0, metadata.SaveCallCount);
    }

    [Fact]
    public async Task Stale_preview_response_does_not_replace_a_newer_selection()
    {
        var library = new RecordingLibraryQueryService();
        var metadata = new OwnerAwareLibraryMetadataGateway(library);
        var notifier = new LibraryActivityNotifier();
        var preview = new BlockingPreviewResolver();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            metadataService: metadata,
            notifier: notifier,
            preview: preview);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibraryCardViewModel first = viewModel.Items[0];
        LibraryCardViewModel second = viewModel.Items[1];
        viewModel.ReplaceSelectionFromGrid([first]);
        await viewModel.SelectAsync(
            first,
            TestContext.Current.CancellationToken);

        preview.BlockNext(first.Id);
        notifier.Publish(LibraryActivityKind.TaxonomyChanged, []);
        await preview.BlockedPreviewStarted.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        viewModel.ReplaceSelectionFromGrid([second]);
        await viewModel.SelectAsync(
            second,
            TestContext.Current.CancellationToken);
        // The new selection must already be correct before the old response is released.
        Assert.Equal(second.DisplayName, viewModel.Inspector.Metadata.DisplayName);
        Assert.Equal(second.Card.MetadataVersion, viewModel.Inspector.Metadata.CurrentVersion);
        Assert.Equal(second.Id, metadata.LoadedDocuments[^1].Owner.Id);
        preview.ReleaseBlockedPreview();
        await Task.Delay(30, TestContext.Current.CancellationToken);

        Assert.Same(second, viewModel.Selection.SingleSelectedItem);
        Assert.Same(second, viewModel.SelectedItem);
        Assert.Equal(second.Id, viewModel.Inspector.AssetId);
        Assert.Equal(
            new MetadataOwner(MetadataOwnerKind.MediaAsset, second.Id),
            viewModel.Inspector.Metadata.Owner);
        Assert.Equal(second.DisplayName, viewModel.Inspector.Metadata.DisplayName);
        Assert.Contains(
            second.Id.ToString(),
            viewModel.Inspector.Preview?.TrustedFullPath,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(
            new[] { first.Id, first.Id, second.Id },
            metadata.LoadedDocuments.Select(document => document.Owner.Id));
        Assert.Equal(0, metadata.SaveCallCount);
    }

    [Fact]
    public async Task Stale_metadata_load_never_becomes_visible_after_selection_changes()
    {
        var library = new RecordingLibraryQueryService();
        var metadata = new BlockingLibraryMetadataService();
        var notifier = new LibraryActivityNotifier();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            metadataService: metadata,
            notifier: notifier);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibraryCardViewModel first = viewModel.Items[0];
        LibraryCardViewModel second = viewModel.Items[1];
        metadata.Names[first.Id] = first.DisplayName!;
        metadata.Names[second.Id] = second.DisplayName!;
        var visibleNames = new List<string?>();
        viewModel.Inspector.Metadata.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(
                    viewModel.Inspector.Metadata.DisplayName))
            {
                visibleNames.Add(viewModel.Inspector.Metadata.DisplayName);
            }
        };
        viewModel.ReplaceSelectionFromGrid([first]);
        await viewModel.SelectAsync(
            first,
            TestContext.Current.CancellationToken);

        metadata.BlockNextLoad();
        notifier.Publish(LibraryActivityKind.TaxonomyChanged, []);
        await metadata.BlockedLoadStarted.WaitAsync(
            TimeSpan.FromSeconds(2),
            TestContext.Current.CancellationToken);

        viewModel.ReplaceSelectionFromGrid([second]);
        Task selectSecond = viewModel.SelectAsync(
            second,
            TestContext.Current.CancellationToken);
        metadata.ReleaseBlockedLoad("stale first");
        await selectSecond;

        Assert.DoesNotContain("stale first", visibleNames);
        Assert.Same(second, viewModel.Selection.SingleSelectedItem);
        Assert.Equal(
            new MetadataOwner(MetadataOwnerKind.MediaAsset, second.Id),
            viewModel.Inspector.Metadata.Owner);
        Assert.Equal(second.DisplayName, viewModel.Inspector.Metadata.DisplayName);
    }

    [Fact]
    public async Task Automatic_refresh_runs_while_the_page_session_is_active()
    {
        var library = new RecordingLibraryQueryService();
        var missing = new RecordingMissingRecordService();
        var automaticRefresh = new ManualPageRefreshLoop();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            missingRecords: missing,
            pageRefresh: automaticRefresh);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, library.SearchCallCount);

        viewModel.StartAutomaticRefresh();
        Assert.Equal(1, automaticRefresh.StartCount);
        await automaticRefresh.InvokeAsync(TestContext.Current.CancellationToken);
        await viewModel.StopAutomaticRefreshAsync();

        Assert.Equal(2, library.SearchCallCount);
        Assert.Equal(2, missing.SearchCallCount);
        Assert.Equal(1, automaticRefresh.StopCount);
    }

    [Fact]
    public async Task Pending_metadata_draft_blocks_periodic_page_refresh()
    {
        var library = new RecordingLibraryQueryService();
        var automaticRefresh = new ManualPageRefreshLoop();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            pageRefresh: automaticRefresh);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            viewModel.Items[0],
            TestContext.Current.CancellationToken);
        viewModel.Inspector.Metadata.DisplayName = "尚未保存的草稿";
        int searchesBefore = library.SearchCallCount;
        viewModel.StartAutomaticRefresh();

        await automaticRefresh.InvokeAsync(TestContext.Current.CancellationToken);

        Assert.Equal(searchesBefore, library.SearchCallCount);
        Assert.Equal("尚未保存的草稿", viewModel.Inspector.Metadata.DisplayName);
        await viewModel.StopAutomaticRefreshAsync();
    }

    [Fact]
    public async Task Superseded_reload_does_not_apply_stale_cards()
    {
        var library = new DelayedTwoSearchLibraryService();
        LibraryViewModel viewModel = CreateViewModel(library);
        Task initialLoad = viewModel.LoadAsync(
            TestContext.Current.CancellationToken);
        await library.WaitForFirstSearchAsync(
            TestContext.Current.CancellationToken);

        Task refresh = viewModel.RefreshCommand.ExecuteAsync(null);
        library.ReleaseFirstSearch();
        await Task.WhenAll(initialLoad, refresh);

        LibraryCardViewModel item = Assert.Single(viewModel.Items);
        Assert.Equal(library.SecondCard.Id, item.Id);
    }

    [Fact]
    public async Task Confirmed_removal_requires_confirmation_and_invalidates_undo()
    {
        var library = new RecordingLibraryQueryService();
        var missing = new RecordingMissingRecordService();
        var dialog = new RecordingMissingRecordDialogService(false);
        var batchEditor = new RecordingLibraryBatchEditorService(
            new LibraryBatchUndoState(true, 1),
            protectedAssetId: missing.Result.Items[0].AssetId);
        Guid expectedAssetId = missing.Result.Items[0].AssetId;
        LibraryViewModel viewModel = CreateViewModel(
            library,
            missingRecords: missing,
            missingDialog: dialog,
            batchEditor: batchEditor);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.MissingRecords.SelectedItem = viewModel.MissingRecords.Items[0];

        await viewModel.RemoveMissingRecordCommand.ExecuteAsync(null);

        Assert.Null(missing.RemovedRequest);
        Assert.Empty(batchEditor.InvalidatedAssetIds);

        dialog.Confirmed = true;
        await viewModel.RemoveMissingRecordCommand.ExecuteAsync(null);

        LibraryRemoveMissingRequest request = Assert.IsType<LibraryRemoveMissingRequest>(
            missing.RemovedRequest);
        Assert.Equal(expectedAssetId, request.AssetId);
        Assert.Equal("C:\\library", request.ExpectedLibraryDirectory);
        Assert.Equal("missing.jpg", request.ExpectedRelativePath);
        Assert.Equal(1L, request.ExpectedLifecycleVersion);
        Assert.Contains(request.AssetId, batchEditor.InvalidatedAssetIds);
        Assert.Empty(viewModel.MissingRecords.Items);
        Assert.Contains("磁盘文件未被删除", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Committed_removal_does_not_report_cancel_when_refresh_is_cancelled()
    {
        var library = new RemovalRefreshBlockingLibraryService();
        var missing = new RecordingMissingRecordService();
        var batchEditor = new RecordingLibraryBatchEditorService(
            new LibraryBatchUndoState(true, 1));
        LibraryViewModel viewModel = CreateViewModel(
            library,
            missingRecords: missing,
            missingDialog: new RecordingMissingRecordDialogService(true),
            batchEditor: batchEditor);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibraryMissingRecordViewModel selected = viewModel.MissingRecords.Items[0];
        viewModel.MissingRecords.SelectedItem = selected;

        Task removal = viewModel.RemoveMissingRecordCommand.ExecuteAsync(null);
        await library.WaitForRefreshAsync(TestContext.Current.CancellationToken);
        viewModel.RemoveMissingRecordCommand.Cancel();
        await removal;

        Assert.Equal(selected.AssetId, missing.RemovedRequest?.AssetId);
        Assert.Contains(selected.AssetId, batchEditor.InvalidatedAssetIds);
        Assert.Equal(
            "失效记录已移除，列表刷新已取消。",
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Committed_removal_does_not_report_failure_when_refresh_throws()
    {
        var library = new RemovalRefreshFailingLibraryService();
        var missing = new RecordingMissingRecordService();
        var batchEditor = new RecordingLibraryBatchEditorService(
            new LibraryBatchUndoState(true, 1));
        LibraryViewModel viewModel = CreateViewModel(
            library,
            missingRecords: missing,
            missingDialog: new RecordingMissingRecordDialogService(true),
            batchEditor: batchEditor);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibraryMissingRecordViewModel selected = viewModel.MissingRecords.Items[0];
        viewModel.MissingRecords.SelectedItem = selected;

        await viewModel.RemoveMissingRecordCommand.ExecuteAsync(null);

        Assert.Equal(selected.AssetId, missing.RemovedRequest?.AssetId);
        Assert.Contains(selected.AssetId, batchEditor.InvalidatedAssetIds);
        Assert.Equal(
            "失效记录已移除，但列表刷新失败。",
            viewModel.StatusMessage);
    }

    [Fact]
    public async Task Restored_record_reappears_with_the_same_identity()
    {
        var library = new RecordingLibraryQueryService();
        var missing = new RecordingMissingRecordService();
        LibraryMissingRecordDto missingRecord = missing.Result.Items[0];
        LibraryViewModel viewModel = CreateViewModel(
            library,
            missingRecords: missing);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(viewModel.Items, item => item.Id == missingRecord.AssetId);

        library.Result.Add(new LibraryAssetDto(
            missingRecord.AssetId,
            missingRecord.ActualFilename,
            missingRecord.DisplayName,
            MediaKind.Image,
            missingRecord.CreatedAtUtc,
            missingRecord.ExpectedMetadataVersion,
            Availability: LibraryAssetAvailability.Available));
        missing.Result = new LibraryMissingRecordListDto(
            "C:\\library",
            0,
            []);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        LibraryCardViewModel restored = Assert.Single(
            viewModel.Items,
            item => item.Id == missingRecord.AssetId);
        Assert.Equal(LibraryAssetAvailability.Available, restored.Availability);
        Assert.Empty(viewModel.MissingRecords.Items);
    }

    [Fact]
    public async Task Failed_removal_keeps_record_and_reports_recheck_requirement()
    {
        var library = new RecordingLibraryQueryService();
        var missing = new RecordingMissingRecordService
        {
            RemoveResult = new LibraryRemoveMissingResult(
                false,
                LibraryMissingRemoveErrorCodes.Reappeared)
        };
        var batchEditor = new RecordingLibraryBatchEditorService(
            new LibraryBatchUndoState(true, 1));
        LibraryViewModel viewModel = CreateViewModel(
            library,
            missingRecords: missing,
            missingDialog: new RecordingMissingRecordDialogService(true),
            batchEditor: batchEditor);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.MissingRecords.SelectedItem = viewModel.MissingRecords.Items[0];

        await viewModel.RemoveMissingRecordCommand.ExecuteAsync(null);

        Assert.Single(viewModel.MissingRecords.Items);
        Assert.Empty(batchEditor.InvalidatedAssetIds);
        Assert.Contains("已恢复", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Removal_uses_preconfirmation_lifecycle_snapshot_after_aba_refresh()
    {
        var library = new RecordingLibraryQueryService();
        var missing = new RecordingMissingRecordService();
        var confirmationStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmationCompletion =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var dialog = new RecordingMissingRecordDialogService(true)
        {
            ConfirmationStarted = confirmationStarted,
            ConfirmationCompletion = confirmationCompletion
        };
        LibraryViewModel viewModel = CreateViewModel(
            library,
            missingRecords: missing,
            missingDialog: dialog);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        LibraryMissingRecordViewModel original =
            viewModel.MissingRecords.Items[0];
        viewModel.MissingRecords.SelectedItem = original;

        Task removal = viewModel.RemoveMissingRecordCommand.ExecuteAsync(null);
        await confirmationStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        LibraryMissingRecordDto current = original.Record with
        {
            ExpectedLifecycleVersion = 3
        };
        missing.Result = new LibraryMissingRecordListDto(
            "C:\\library",
            1,
            [current]);
        viewModel.MissingRecords.Apply(missing.Result);
        Assert.NotSame(
            original,
            viewModel.MissingRecords.SelectedItem);
        Assert.Equal(
            3L,
            viewModel.MissingRecords.SelectedItem
                ?.ExpectedLifecycleVersion);

        confirmationCompletion.SetResult(true);
        await removal;

        LibraryRemoveMissingRequest request =
            Assert.IsType<LibraryRemoveMissingRequest>(
                missing.RemovedRequest);
        Assert.Equal(original.AssetId, request.AssetId);
        Assert.Equal(
            original.ExpectedMetadataVersion,
            request.ExpectedMetadataVersion);
        Assert.Equal(
            original.RelativePath,
            request.ExpectedRelativePath);
        Assert.Equal(1L, request.ExpectedLifecycleVersion);
    }

    [Fact]
    public async Task Removal_uses_current_lifecycle_for_new_selection()
    {
        var library = new RecordingLibraryQueryService();
        var missing = new RecordingMissingRecordService();
        missing.Result = new LibraryMissingRecordListDto(
            "C:\\library",
            1,
            [missing.Result.Items[0] with
            {
                ExpectedLifecycleVersion = 3
            }]);
        LibraryViewModel viewModel = CreateViewModel(
            library,
            missingRecords: missing,
            missingDialog: new RecordingMissingRecordDialogService(true));
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.MissingRecords.SelectedItem =
            viewModel.MissingRecords.Items[0];

        await viewModel.RemoveMissingRecordCommand.ExecuteAsync(null);

        Assert.Equal(
            3L,
            missing.RemovedRequest?.ExpectedLifecycleVersion);
    }

    [Fact]
    public async Task Search_reloads_cards_and_selection_loads_formal_metadata()
    {
        var library = new RecordingLibraryQueryService();
        var metadataGateway = new RecordingMetadataGateway();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            metadataService: metadataGateway);

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.SearchText = "杭州";
        await viewModel.ApplySearchAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            viewModel.Items[0],
            TestContext.Current.CancellationToken);

        Assert.Equal("杭州", library.LastQuery?.SearchText);
        Assert.Equal(
            new MetadataOwner(MetadataOwnerKind.MediaAsset, library.Result[0].Id),
            metadataGateway.LoadedOwner);
    }

    [Fact]
    public async Task Searching_names_and_music_tags_publishes_the_selected_scope()
    {
        var library = new RecordingLibraryQueryService();
        LibraryViewModel viewModel = CreateViewModel(library);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.SearchText = "Lantern";

        await viewModel.ApplySearchScopeAsync(
            LibrarySearchScope.NamesAndMusicTags,
            TestContext.Current.CancellationToken);

        Assert.Equal("Lantern", library.LastQuery?.SearchText);
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            library.LastQuery?.SearchScope);
        Assert.Equal(
            LibrarySearchScope.NamesAndMusicTags,
            viewModel.Filter.AppliedQuery.SearchScope);
    }

    [Fact]
    public async Task Reveal_command_passes_only_registered_asset_id()
    {
        var reveal = new FakeRevealService();
        var library = new RecordingLibraryQueryService();
        LibraryViewModel viewModel = CreateViewModel(library, reveal: reveal);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.ApplySearchAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            viewModel.Items[0],
            TestContext.Current.CancellationToken);

        await viewModel.RevealSelectedCommand.ExecuteAsync(null);

        Assert.Equal(library.Result[0].Id, reveal.RevealedId);
    }

    [Fact]
    public async Task Applying_filter_clears_selection_but_sorting_preserves_it()
    {
        var library = new RecordingLibraryQueryService();
        LibraryViewModel viewModel = CreateViewModel(library);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.Selection.ReplaceFromGrid(
            [viewModel.Items[0]],
            viewModel.Items.ToArray());
        LibraryQuery filter = LibraryQuery.Create(
            null,
            LibraryMediaFilter.All,
            [],
            null,
            [],
            false,
            false,
            true,
            LibraryDisplayNameFilter.All,
            LibrarySortField.CreatedAt,
            LibrarySortDirection.Descending);

        await viewModel.ApplyFilterAsync(
            filter,
            TestContext.Current.CancellationToken);

        Assert.Equal(0, viewModel.Selection.SelectedCount);
        Assert.Equal("查询条件已变化，已取消选择。", viewModel.StatusMessage);

        viewModel.Selection.ReplaceFromGrid(
            [viewModel.Items[0]],
            viewModel.Items.ToArray());
        await viewModel.ChangeSortAsync(
            LibrarySortField.ActualFilename,
            LibrarySortDirection.Ascending,
            TestContext.Current.CancellationToken);

        Assert.Equal(1, viewModel.Selection.SelectedCount);
        Assert.Equal(
            LibrarySortField.ActualFilename,
            library.LastQuery?.SortField);
    }

    [Fact]
    public async Task Apply_and_clear_filter_switch_the_same_vm_result_set()
    {
        var library = new RecordingLibraryQueryService();
        LibraryAssetDto video = library.Result[1];
        LibraryAssetDto[] books =
        [
            new(
                Guid.Parse("81818181-8181-8181-8181-818181818181"),
                "chapter-one.pdf",
                "第一本电子书",
                MediaKind.EBook,
                DateTimeOffset.Parse("2026-08-24T10:00:00Z"),
                5),
            new(
                Guid.Parse("82828282-8282-8282-8282-828282828282"),
                "chapter-two.epub",
                "第二本电子书",
                MediaKind.EBook,
                DateTimeOffset.Parse("2026-08-25T10:00:00Z"),
                6),
            new(
                Guid.Parse("83838383-8383-8383-8383-838383838383"),
                "chapter-three.pdf",
                "第三本电子书",
                MediaKind.EBook,
                DateTimeOffset.Parse("2026-08-26T10:00:00Z"),
                7)
        ];
        library.Result.Clear();
        library.Result.AddRange(books);
        library.Result.Add(video);
        library.SearchHandler = (query, _) =>
            Task.FromResult<IReadOnlyList<LibraryAssetDto>>(
                query.Media switch
                {
                    LibraryMediaFilter.EBook => books,
                    LibraryMediaFilter.Image => [],
                    _ => [.. books, video]
                });
        LibraryViewModel viewModel = CreateViewModel(library);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(4, viewModel.Items.Count);

        LibraryQuery ebookFilter = LibraryQuery.Create(
            null,
            LibraryMediaFilter.EBook,
            [],
            null,
            [],
            false,
            false,
            false,
            LibraryDisplayNameFilter.All,
            LibrarySortField.CreatedAt,
            LibrarySortDirection.Descending);
        Assert.True(await viewModel.TryApplyFilterCandidateAsync(
            ebookFilter,
            TestContext.Current.CancellationToken),
            viewModel.StatusMessage);

        Assert.Equal(3, viewModel.Items.Count);
        Assert.All(
            viewModel.Items,
            item => Assert.Equal(MediaKind.EBook, item.MediaKind));
        Assert.Equal(
            LibraryMediaFilter.EBook,
            library.LastQuery?.Media);

        LibraryQuery imageFilter = LibraryQuery.Create(
            null,
            LibraryMediaFilter.Image,
            [],
            null,
            [],
            false,
            false,
            false,
            LibraryDisplayNameFilter.All,
            LibrarySortField.CreatedAt,
            LibrarySortDirection.Descending);
        Assert.True(await viewModel.TryApplyFilterCandidateAsync(
            imageFilter,
            TestContext.Current.CancellationToken),
            viewModel.StatusMessage);
        Assert.Empty(viewModel.Items);

        Assert.True(await viewModel.TryApplyFilterCandidateAsync(
            viewModel.Filter.BuildClearedQuery(),
            TestContext.Current.CancellationToken),
            viewModel.StatusMessage);
        Assert.Equal(4, viewModel.Items.Count);
        Assert.Equal(
            LibraryMediaFilter.All,
            library.LastQuery?.Media);
    }

    [Fact]
    public async Task Restrictive_empty_results_reset_clears_search_and_filters_but_preserves_sort()
    {
        Visibility? visibilityFromLastNotification = null;
        (LibraryViewModel viewModel,
            RecordingLibraryQueryService library,
            LibraryAssetDto asset) =
            await CreateRestrictiveEmptyResultsAsync(
                TestContext.Current.CancellationToken,
                observedViewModel =>
                {
                    observedViewModel.PropertyChanged += (_, args) =>
                    {
                        if (args.PropertyName
                            == nameof(
                                LibraryViewModel
                                    .LibraryEmptyResultsResetVisibility))
                        {
                            visibilityFromLastNotification =
                                observedViewModel
                                    .LibraryEmptyResultsResetVisibility;
                        }
                    };
                });
        Assert.Equal(
            Visibility.Visible,
            visibilityFromLastNotification);
        Assert.True(
            viewModel.ResetLibraryEmptyResultsCommand.CanExecute(null));
        Assert.Equal(
            Visibility.Visible,
            viewModel.LibraryEmptyResultsResetVisibility);
        library.Result.Add(asset);
        int searchCallsBeforeReset = library.SearchCallCount;

        await viewModel.ResetLibraryEmptyResultsCommand.ExecuteAsync(null);

        Assert.Equal(searchCallsBeforeReset + 1, library.SearchCallCount);
        Assert.Single(viewModel.Items);
        Assert.Equal(string.Empty, viewModel.SearchText);
        Assert.Null(viewModel.Filter.AppliedQuery.SearchText);
        Assert.Equal(
            LibraryMediaFilter.All,
            viewModel.Filter.AppliedQuery.Media);
        Assert.Empty(viewModel.Filter.AppliedQuery.AuthorIds);
        Assert.Null(viewModel.Filter.AppliedQuery.SeriesId);
        Assert.Empty(viewModel.Filter.AppliedQuery.TagIds);
        Assert.False(viewModel.Filter.AppliedQuery.MissingAuthors);
        Assert.False(viewModel.Filter.AppliedQuery.MissingSeries);
        Assert.False(viewModel.Filter.AppliedQuery.MissingTags);
        Assert.Equal(
            LibraryDisplayNameFilter.All,
            viewModel.Filter.AppliedQuery.DisplayName);
        Assert.Equal(
            LibraryLifecycleState.Active,
            viewModel.Filter.AppliedQuery.LifecycleState);
        Assert.Equal(
            LibraryReadingProgressFilter.All,
            viewModel.Filter.AppliedQuery.ReadingProgress);
        Assert.Equal(
            LibraryFavoriteFilter.All,
            viewModel.Filter.AppliedQuery.FavoriteFilter);
        Assert.Equal(
            LibrarySortField.ActualFilename,
            viewModel.Filter.AppliedQuery.SortField);
        Assert.Equal(
            LibrarySortDirection.Descending,
            viewModel.Filter.AppliedQuery.SortDirection);
        Assert.Empty(viewModel.Filter.ActiveChips);
        Assert.False(
            viewModel.ResetLibraryEmptyResultsCommand.CanExecute(null));
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.LibraryEmptyResultsResetVisibility);
    }

    [Fact]
    public async Task Default_or_sort_only_empty_results_do_not_offer_reset()
    {
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(
            StartupState.Ready,
            "Library ready.",
            []));
        LibraryViewModel viewModel = CreateViewModel(
            library,
            startupCoordinator: startup);

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.Items);
        Assert.False(
            viewModel.ResetLibraryEmptyResultsCommand.CanExecute(null));
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.LibraryEmptyResultsResetVisibility);

        await viewModel.ChangeSortAsync(
            LibrarySortField.ActualFilename,
            LibrarySortDirection.Ascending,
            TestContext.Current.CancellationToken);

        Assert.Empty(viewModel.Items);
        Assert.False(
            viewModel.ResetLibraryEmptyResultsCommand.CanExecute(null));
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.LibraryEmptyResultsResetVisibility);
    }

    [Fact]
    public async Task Empty_results_reset_rejects_search_and_filter_drafts_before_query()
    {
        (LibraryViewModel viewModel,
            RecordingLibraryQueryService library,
            _) =
            await CreateRestrictiveEmptyResultsAsync(
                TestContext.Current.CancellationToken);
        var draftSearchStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDraftSearch =
            new TaskCompletionSource<IReadOnlyList<LibraryAssetDto>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        library.SearchHandler = async (_, cancellationToken) =>
        {
            draftSearchStarted.TrySetResult();
            return await releaseDraftSearch.Task.WaitAsync(cancellationToken);
        };

        viewModel.SearchText = "draft-search";
        await draftSearchStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        int callsWhileSearching = library.SearchCallCount;
        Assert.False(
            viewModel.ResetLibraryEmptyResultsCommand.CanExecute(null));

        await viewModel.ResetLibraryEmptyResultsCommand.ExecuteAsync(null);

        Assert.Equal(callsWhileSearching, library.SearchCallCount);
        Assert.Equal("draft-search", viewModel.SearchText);
        releaseDraftSearch.SetResult([]);
        await WaitUntilAsync(
            () => viewModel.Filter.AppliedQuery.SearchText
                == "draft-search",
            TestContext.Current.CancellationToken);
        await WaitUntilAsync(
            () => viewModel.ResetLibraryEmptyResultsCommand
                .CanExecute(null),
            TestContext.Current.CancellationToken);

        viewModel.Filter.BeginEdit();
        viewModel.Filter.Media = LibraryMediaFilter.Video;
        int callsWithFilterDraft = library.SearchCallCount;
        Assert.False(
            viewModel.ResetLibraryEmptyResultsCommand.CanExecute(null));

        await viewModel.ResetLibraryEmptyResultsCommand.ExecuteAsync(null);

        Assert.Equal(callsWithFilterDraft, library.SearchCallCount);
        Assert.Equal(
            "draft-search",
            viewModel.Filter.AppliedQuery.SearchText);
    }

    [Fact]
    public async Task Committed_empty_results_reset_failure_keeps_new_query_without_stale_action()
    {
        (LibraryViewModel viewModel,
            RecordingLibraryQueryService library,
            _) =
            await CreateRestrictiveEmptyResultsAsync(
                TestContext.Current.CancellationToken);
        library.SearchHandler = (_, _) =>
            Task.FromException<IReadOnlyList<LibraryAssetDto>>(
                new InvalidOperationException("reset-refresh-failed"));

        await viewModel.ResetLibraryEmptyResultsCommand.ExecuteAsync(null);

        Assert.Empty(viewModel.Items);
        Assert.Equal(string.Empty, viewModel.SearchText);
        Assert.Null(viewModel.Filter.AppliedQuery.SearchText);
        Assert.Equal(
            LibraryMediaFilter.All,
            viewModel.Filter.AppliedQuery.Media);
        Assert.Equal(
            LibrarySortField.ActualFilename,
            viewModel.Filter.AppliedQuery.SortField);
        Assert.Equal(
            LibrarySortDirection.Descending,
            viewModel.Filter.AppliedQuery.SortDirection);
        Assert.False(viewModel.IsBusy);
        Assert.False(
            viewModel.ResetLibraryEmptyResultsCommand.CanExecute(null));
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.LibraryEmptyResultsResetVisibility);
        Assert.NotEmpty(viewModel.StatusMessage);
    }

    [Fact]
    public async Task Newer_search_supersedes_pending_empty_results_reset()
    {
        (LibraryViewModel viewModel,
            RecordingLibraryQueryService library,
            LibraryAssetDto asset) =
            await CreateRestrictiveEmptyResultsAsync(
                TestContext.Current.CancellationToken);
        var resetStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReset =
            new TaskCompletionSource<IReadOnlyList<LibraryAssetDto>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        library.SearchHandler = async (query, cancellationToken) =>
        {
            if (query.SearchText is null)
            {
                resetStarted.TrySetResult();
                return await releaseReset.Task.WaitAsync(cancellationToken);
            }

            return [asset];
        };

        Task resetTask =
            viewModel.ResetLibraryEmptyResultsCommand.ExecuteAsync(null);
        await resetStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.SearchText = "newer-search";
        releaseReset.SetResult([asset]);

        await resetTask.WaitAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(
            () => viewModel.Filter.AppliedQuery.SearchText
                    == "newer-search"
                && viewModel.Items.Count == 1,
            TestContext.Current.CancellationToken);

        Assert.Equal(
            "newer-search",
            viewModel.Filter.AppliedQuery.SearchText);
        Assert.Single(viewModel.Items);
        Assert.False(
            viewModel.ResetLibraryEmptyResultsCommand.CanExecute(null));
    }

    [Fact]
    public async Task Current_filter_clears_selection_only_when_query_changes()
    {
        var library = new RecordingLibraryQueryService();
        LibraryViewModel viewModel = CreateViewModel(library);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.Selection.ReplaceFromGrid(
            viewModel.Items,
            viewModel.Items);
        viewModel.Filter.BeginEdit();
        viewModel.Filter.ApplyDraft();

        await viewModel.ApplyCurrentFilterAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(2, viewModel.Selection.SelectedCount);
        Assert.NotEqual("查询条件已变化，已取消选择。", viewModel.StatusMessage);

        viewModel.Filter.BeginEdit();
        viewModel.Filter.MissingTags = true;
        viewModel.Filter.ApplyDraft();
        await viewModel.ApplyCurrentFilterAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(0, viewModel.Selection.SelectedCount);
        Assert.Equal("查询条件已变化，已取消选择。", viewModel.StatusMessage);
    }

    [Fact]
    public async Task Load_reads_persisted_sort_only_once()
    {
        var sort = new RecordingSortPreferenceService(
            new LibrarySortPreference(
                LibrarySortField.DisplayName,
                LibrarySortDirection.Ascending));
        LibraryViewModel viewModel = CreateViewModel(
            new RecordingLibraryQueryService(),
            sortPreferences: sort);

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, sort.LoadCount);
        Assert.Equal(LibrarySortField.DisplayName, viewModel.Filter.AppliedQuery.SortField);
    }

    [Fact]
    public void Multi_selection_summary_counts_each_media_kind()
    {
        LibrarySelectionSummaryViewModel summary =
            LibrarySelectionSummaryViewModel.From([
                SummaryCard(MediaKind.Image),
                SummaryCard(MediaKind.Image),
                SummaryCard(MediaKind.Video),
                SummaryCard(MediaKind.Audio)
            ]);

        Assert.Equal(4, summary.TotalCount);
        Assert.Equal(2, summary.ImageCount);
        Assert.Equal(1, summary.VideoCount);
        Assert.Equal(1, summary.AudioCount);
    }

    [Fact]
    public async Task Batch_edit_passes_only_versioned_selection_and_refreshes_once()
    {
        var dialog = new RecordingLibraryBatchEditDialogService(applied: true);
        var library = new RecordingLibraryQueryService();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            dialog: dialog);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.Selection.ReplaceFromGrid(
            viewModel.Items.Take(2),
            viewModel.Items);

        await viewModel.BatchEditCommand.ExecuteAsync(null);

        Assert.Equal(2, dialog.Selection.Count);
        Assert.All(dialog.Selection, entry =>
            Assert.True(entry.ExpectedMetadataVersion >= 0));
        Assert.Equal(2, library.SearchCallCount);
    }

    [Fact]
    public async Task Batch_result_and_activity_notification_are_coalesced_to_one_refresh()
    {
        var notifier = new LibraryActivityNotifier();
        var library = new RecordingLibraryQueryService();
        var dialog = new RecordingLibraryBatchEditDialogService(
            applied: true,
            onShow: () => notifier.Publish(
                LibraryActivityKind.BatchChanged,
                library.Result.Select(item => item.Id).ToArray()));
        LibraryViewModel viewModel = CreateViewModel(
            library,
            dialog: dialog,
            notifier: notifier);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.Selection.ReplaceFromGrid(viewModel.Items, viewModel.Items);

        await viewModel.BatchEditCommand.ExecuteAsync(null);

        Assert.Equal(2, library.SearchCallCount);
    }

    [Fact]
    public async Task Taxonomy_name_change_notification_refreshes_visible_library_metadata()
    {
        var notifier = new LibraryActivityNotifier();
        var library = new RecordingLibraryQueryService();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            notifier: notifier);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        notifier.Publish(LibraryActivityKind.TaxonomyChanged, []);
        while (library.SearchCallCount < 2)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Equal(2, library.SearchCallCount);
    }

    [Fact]
    public async Task Activity_is_ignored_after_the_page_session_stops()
    {
        var notifier = new LibraryActivityNotifier();
        var library = new RecordingLibraryQueryService();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            notifier: notifier);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.StopAutomaticRefreshAsync();
        int searchesBefore = library.SearchCallCount;

        notifier.Publish(LibraryActivityKind.TaxonomyChanged, []);
        await Task.Delay(30, TestContext.Current.CancellationToken);

        Assert.Equal(searchesBefore, library.SearchCallCount);
    }

    [Fact]
    public async Task Failed_batch_dialog_preserves_selection_without_reload()
    {
        var dialog = new RecordingLibraryBatchEditDialogService(applied: false);
        var library = new RecordingLibraryQueryService();
        LibraryViewModel viewModel = CreateViewModel(library, dialog: dialog);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.Selection.ReplaceFromGrid(viewModel.Items, viewModel.Items);

        await viewModel.BatchEditCommand.ExecuteAsync(null);

        Assert.Equal(2, viewModel.Selection.SelectedCount);
        Assert.Equal(1, library.SearchCallCount);
    }

    [Fact]
    public async Task Successful_batch_refresh_drops_assets_no_longer_matching_query()
    {
        var library = new RecordingLibraryQueryService();
        var dialog = new RecordingLibraryBatchEditDialogService(
            applied: true,
            onShow: () => library.Result.RemoveAt(1));
        LibraryViewModel viewModel = CreateViewModel(library, dialog: dialog);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        viewModel.Selection.ReplaceFromGrid(viewModel.Items, viewModel.Items);

        await viewModel.BatchEditCommand.ExecuteAsync(null);

        Assert.Single(viewModel.Items);
        Assert.Equal(1, viewModel.Selection.SelectedCount);
    }

    [Fact]
    public void Undo_state_change_hides_the_banner()
    {
        var batchEditor = new RecordingLibraryBatchEditorService(
            new LibraryBatchUndoState(true, 2));
        LibraryViewModel viewModel = CreateViewModel(
            new RecordingLibraryQueryService(),
            batchEditor: batchEditor);

        batchEditor.PublishUndoState(LibraryBatchUndoState.Unavailable);

        Assert.False(viewModel.CanUndoBatch);
    }

    [Fact]
    public async Task Undo_success_refreshes_once_and_reports_restored_count()
    {
        var library = new RecordingLibraryQueryService();
        var batchEditor = new RecordingLibraryBatchEditorService(
            new LibraryBatchUndoState(true, 2),
            new LibraryBatchUndoResult(true, 2, null));
        LibraryViewModel viewModel = CreateViewModel(
            library,
            batchEditor: batchEditor);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        await viewModel.UndoBatchCommand.ExecuteAsync(null);

        Assert.Equal(2, library.SearchCallCount);
        Assert.Contains("已撤销", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.False(viewModel.CanUndoBatch);
    }

    [Theory]
    [InlineData(
        "library.batch.undo.version_conflict",
        "资料已在撤销后发生变化，无法撤销上一批修改。")]
    [InlineData(
        "library.batch.undo.unavailable",
        "当前没有可撤销的批量修改。")]
    public async Task Stable_undo_errors_are_mapped_and_consume_the_banner(
        string errorCode,
        string expectedMessage)
    {
        var batchEditor = new RecordingLibraryBatchEditorService(
            new LibraryBatchUndoState(true, 2),
            new LibraryBatchUndoResult(
                false,
                0,
                errorCode));
        LibraryViewModel viewModel = CreateViewModel(
            new RecordingLibraryQueryService(),
            batchEditor: batchEditor);

        await viewModel.UndoBatchCommand.ExecuteAsync(null);

        Assert.False(viewModel.CanUndoBatch);
        Assert.Equal(expectedMessage, viewModel.StatusMessage);
    }

    [Fact]
    public async Task Unrelated_single_save_preserves_batch_undo()
    {
        var library = new RecordingLibraryQueryService();
        Guid protectedAssetId = library.Result[1].Id;
        var batchEditor = new RecordingLibraryBatchEditorService(
            new LibraryBatchUndoState(true, 1),
            protectedAssetId: protectedAssetId);
        LibraryViewModel viewModel = CreateViewModel(
            library,
            batchEditor: batchEditor);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.SelectAsync(
            viewModel.Items[0],
            TestContext.Current.CancellationToken);

        viewModel.Inspector.Metadata.DisplayName = "单项修改";
        await viewModel.Inspector.Metadata.FlushAsync(
            TestContext.Current.CancellationToken);

        Assert.Contains(library.Result[0].Id, batchEditor.InvalidatedAssetIds);
        Assert.True(viewModel.CanUndoBatch);
    }

    [Fact]
    public async Task Explicit_comic_folder_preview_requires_confirmation_and_imports_one_volume()
    {
        string sha = new('D', 64);
        var preview = new ExplicitComicFolderPreview(
            @"C:\Comics\Volume One",
            "Volume One",
            ComicSourceManifest.FromDirectory(
                [new ComicDirectoryFile("1.png", 4096, sha)],
                [],
                [
                    new ComicContentPage(
                        ComicDirectoryIdentity.PageId("1.png", sha),
                        "1.png",
                        0,
                        ComicImageFormat.Png,
                        4096,
                        sha,
                        1,
                        1,
                        null)
                ]),
            "review-fingerprint",
            DateTimeOffset.Parse("2026-10-26T12:00:00Z"),
            TargetAvailable: true);
        var import = new RecordingComicFolderImportService
        {
            Preview = preview,
            Result = new ExplicitComicFolderImportResult(
                ExplicitComicFolderImportOutcome.Completed,
                null,
                Guid.Parse("22222222-3333-4444-8555-666666666666"),
                Guid.Parse("77777777-8888-4999-8aaa-bbbbbbbbbbbb"),
                "Volume One")
        };
        var picker = new RecordingFolderPicker(preview.SourceDirectory);
        LibraryViewModel viewModel = CreateViewModel(
            new RecordingLibraryQueryService(),
            comicFolderImport: import,
            folderPicker: picker);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        await viewModel.ChooseComicFolderForImportCommand.ExecuteAsync(null);

        Assert.Equal(preview.SourceDirectory, picker.SelectedSource);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.ComicFolderImportReviewVisibility);
        Assert.Contains(
            preview.SourceDirectory,
            viewModel.ComicFolderImportReviewText,
            StringComparison.Ordinal);
        Assert.Contains(
            "页数 1",
            viewModel.ComicFolderImportReviewText,
            StringComparison.Ordinal);
        Assert.Contains(
            "图片目录",
            viewModel.ComicFolderImportReviewText,
            StringComparison.Ordinal);
        Assert.Contains(
            preview.SourceLength.ToString("N0"),
            viewModel.ComicFolderImportReviewText,
            StringComparison.Ordinal);
        Assert.Contains(
            preview.SourceSha256,
            viewModel.ComicFolderImportReviewText,
            StringComparison.Ordinal);
        Assert.Contains("Volume One", viewModel.ComicFolderImportTargetText);
        Assert.True(viewModel.ConfirmComicFolderImportCommand.CanExecute(null));
        viewModel.ComicFolderImportTargetFilename = "Renamed Volume";

        await viewModel.ConfirmComicFolderImportCommand.ExecuteAsync(null);

        ExplicitComicFolderImportConfirmation confirmation =
            Assert.IsType<ExplicitComicFolderImportConfirmation>(
                import.LastConfirmation);
        Assert.True(confirmation.ConfirmImport);
        Assert.Equal("review-fingerprint", confirmation.ReviewFingerprint);
        Assert.Equal("Renamed Volume", confirmation.TargetFilename);
        Assert.Contains("单卷", viewModel.ComicFolderImportStatusMessage);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.ComicFolderImportReviewVisibility);
    }

    [Fact]
    public void Active_inbox_scan_disables_explicit_comic_folder_picker()
    {
        var import = new RecordingComicFolderImportService
        {
            CoordinationStatus = new InboxExclusiveWorkStatus(
                ScanActive: true,
                ScanPending: false,
                ExplicitImportActive: false,
                ExplicitImportPending: false)
        };
        LibraryViewModel viewModel = CreateViewModel(
            new RecordingLibraryQueryService(),
            comicFolderImport: import);

        viewModel.RefreshComicFolderImportCoordinationStatus();

        Assert.False(viewModel.ChooseComicFolderForImportCommand.CanExecute(null));
        Assert.Contains(
            "正在",
            viewModel.ComicFolderImportCoordinationText,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task New_picker_selection_clears_previous_preview_before_picker_returns()
    {
        ExplicitComicFolderPreview preview = DirectoryPreview();
        var picker = new RecordingFolderPicker(preview.SourceDirectory);
        var import = new RecordingComicFolderImportService
        {
            Preview = preview
        };
        LibraryViewModel viewModel = CreateViewModel(
            new RecordingLibraryQueryService(),
            comicFolderImport: import,
            folderPicker: picker);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.ChooseComicFolderForImportCommand.ExecuteAsync(null);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.ComicFolderImportReviewVisibility);

        picker.PickStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        picker.PickCompletion =
            new TaskCompletionSource<string?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        Task choose = viewModel.ChooseComicFolderForImportCommand
            .ExecuteAsync(null);
        await picker.PickStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.ComicFolderImportReviewVisibility);
        Assert.False(viewModel.ConfirmComicFolderImportCommand.CanExecute(null));

        picker.PickCompletion.SetResult(null);
        await choose;
    }

    [Fact]
    public async Task Cancelled_comic_folder_preview_does_not_publish_late_result()
    {
        ExplicitComicFolderPreview preview = DirectoryPreview();
        var previewStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var previewCompletion =
            new TaskCompletionSource<ExplicitComicFolderPreview>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var import = new RecordingComicFolderImportService
        {
            PreviewStarted = previewStarted,
            PreviewCompletion = previewCompletion
        };
        LibraryViewModel viewModel = CreateViewModel(
            new RecordingLibraryQueryService(),
            comicFolderImport: import,
            folderPicker: new RecordingFolderPicker(
                preview.SourceDirectory));
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);

        Task choose = viewModel.ChooseComicFolderForImportCommand
            .ExecuteAsync(null);
        await previewStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        viewModel.CancelComicFolderImportCommand.Execute(null);
        previewCompletion.SetResult(preview);
        await choose;

        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Collapsed,
            viewModel.ComicFolderImportReviewVisibility);
    }

    [Fact]
    public async Task Queued_import_refreshes_coordination_and_blocks_duplicate_confirm()
    {
        ExplicitComicFolderPreview preview = DirectoryPreview();
        var importStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var importCompletion =
            new TaskCompletionSource<ExplicitComicFolderImportResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var import = new RecordingComicFolderImportService
        {
            Preview = preview,
            ImportStarted = importStarted,
            ImportCompletion = importCompletion
        };
        LibraryViewModel viewModel = CreateViewModel(
            new RecordingLibraryQueryService(),
            comicFolderImport: import,
            folderPicker: new RecordingFolderPicker(
                preview.SourceDirectory));
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.ChooseComicFolderForImportCommand.ExecuteAsync(null);
        import.CoordinationStatus = new InboxExclusiveWorkStatus(
            ScanActive: true,
            ScanPending: false,
            ExplicitImportActive: false,
            ExplicitImportPending: true);

        Task confirm = viewModel.ConfirmComicFolderImportCommand
            .ExecuteAsync(null);
        await importStarted.Task.WaitAsync(
            TestContext.Current.CancellationToken);

        Assert.Contains(
            "正在",
            viewModel.ComicFolderImportCoordinationText,
            StringComparison.Ordinal);
        Assert.False(viewModel.ConfirmComicFolderImportCommand.CanExecute(null));

        importCompletion.SetResult(new ExplicitComicFolderImportResult(
            ExplicitComicFolderImportOutcome.Completed,
            null,
            Guid.Parse("22222222-3333-4444-8555-666666666666"),
            Guid.Parse("77777777-8888-4999-8aaa-bbbbbbbbbbbb"),
            "Volume One"));
        await confirm;
    }

    [Fact]
    public async Task Rejecting_ui_gate_preserves_preview_and_skips_backend_import()
    {
        ExplicitComicFolderPreview preview = DirectoryPreview();
        var import = new RecordingComicFolderImportService
        {
            Preview = preview
        };
        var uiWrites = new UiWriteGate(new MediaOperationCoordinator());
        LibraryViewModel viewModel = CreateViewModel(
            new RecordingLibraryQueryService(),
            comicFolderImport: import,
            folderPicker: new RecordingFolderPicker(
                preview.SourceDirectory),
            uiWrites: uiWrites);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.ChooseComicFolderForImportCommand.ExecuteAsync(null);
        uiWrites.StopAccepting();

        await viewModel.ConfirmComicFolderImportCommand.ExecuteAsync(null);

        Assert.Equal(0, import.ImportCalls);
        Assert.Contains(
            "正在关闭",
            viewModel.ComicFolderImportStatusMessage,
            StringComparison.Ordinal);
        Assert.Equal(
            Microsoft.UI.Xaml.Visibility.Visible,
            viewModel.ComicFolderImportReviewVisibility);
    }

    [Theory]
    [InlineData(
        ExplicitComicFolderImportOutcome.Completed,
        "单卷")]
    [InlineData(
        ExplicitComicFolderImportOutcome.CleanupPending,
        "清理仍待完成")]
    public async Task Import_result_is_preserved_when_library_refresh_fails(
        ExplicitComicFolderImportOutcome outcome,
        string expectedOutcome)
    {
        ExplicitComicFolderPreview preview = DirectoryPreview();
        var completion = new TaskCompletionSource<ExplicitComicFolderPreview>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        completion.SetResult(preview);
        var library = new RecordingLibraryQueryService();
        var import = new RecordingComicFolderImportService
        {
            PreviewCompletion = completion,
            Result = new ExplicitComicFolderImportResult(
                outcome,
                null,
                Guid.Parse("22222222-3333-4444-8555-666666666666"),
                Guid.Parse("77777777-8888-4999-8aaa-bbbbbbbbbbbb"),
                "Volume One")
        };
        LibraryViewModel viewModel = CreateViewModel(
            library,
            comicFolderImport: import,
            folderPicker: new RecordingFolderPicker(
                preview.SourceDirectory));
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        await viewModel.ChooseComicFolderForImportCommand.ExecuteAsync(null);
        library.SearchException = new IOException("refresh failed");

        await viewModel.ConfirmComicFolderImportCommand.ExecuteAsync(null);

        Assert.Contains(
            expectedOutcome,
            viewModel.ComicFolderImportStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains("刷新失败", viewModel.ComicFolderImportStatusMessage);
        Assert.Contains(
            "22222222-3333-4444-8555-666666666666",
            viewModel.ComicFolderImportStatusMessage,
            StringComparison.Ordinal);
        Assert.Contains(
            "77777777-8888-4999-8aaa-bbbbbbbbbbbb",
            viewModel.ComicFolderImportStatusMessage,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Bookmark_target_open_synchronizes_grid_from_existing_selection(
        bool reverse)
    {
        Guid firstId =
            Guid.Parse("81818181-8181-4181-8181-818181818181");
        Guid secondId =
            Guid.Parse("82828282-8282-4282-8282-828282828282");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            firstId,
            "first.pdf",
            "First",
            MediaKind.EBook,
            DateTimeOffset.Parse("2026-12-03T08:00:00Z"),
            MetadataVersion: 3,
            LifecycleVersion: 1,
            LifecycleState: LibraryLifecycleState.Active));
        library.Result.Add(new LibraryAssetDto(
            secondId,
            "second.pdf",
            "Second",
            MediaKind.EBook,
            DateTimeOffset.Parse("2026-12-03T08:01:00Z"),
            MetadataVersion: 4,
            LifecycleVersion: 1,
            LifecycleState: LibraryLifecycleState.Active));
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(cancellationToken);
        Guid initialId = reverse ? firstId : secondId;
        Guid targetId = reverse ? secondId : firstId;
        LibraryCardViewModel initial = viewModel.Items.Single(
            item => item.Id == initialId);
        var grid = new RecordingGridSelection(initial);
        viewModel.ReplaceSelectionFromGrid([initial]);
        await viewModel.SelectAsync(initial, cancellationToken);
        Assert.True(LibraryProgrammaticSelection.TryCaptureOpenContext(
            viewModel,
            grid,
            userSelectionGeneration: 0,
            out EBookBookmarkSearchLibraryContext startingContext));

        bool opened =
            await LibraryProgrammaticSelection.OpenSearchTargetAndSynchronizeAsync(
                viewModel,
                grid,
                targetId,
                startingContext,
                currentUserSelectionGeneration: () => 0,
                isRequestCurrent: null,
                confirmSynchronizedTarget: null,
                cancellationToken);

        Assert.True(opened);
        Assert.Equal(targetId, grid.SingleSelectedItem?.Id);
        Assert.Equal(targetId, viewModel.SelectedItem?.Id);
        Assert.Equal(targetId, viewModel.Selection.SingleSelectedItem?.Id);
        Assert.Equal(targetId, viewModel.Inspector.AssetId);
        Assert.True(LibraryProgrammaticSelection.IsCurrentTarget(
            viewModel,
            grid,
            targetId));
    }

    [Fact]
    public async Task Bookmark_target_open_from_empty_selection_clears_filters_and_selects_exact_target()
    {
        Guid firstId =
            Guid.Parse("8c100000-1000-4000-8000-000000000001");
        Guid targetId =
            Guid.Parse("8c100000-1000-4000-8000-000000000002");
        RecordingLibraryQueryService library = EbookLibrary(
            (firstId, "First", 0),
            (targetId, "Target", 1));
        library.SearchHandler = (query, _) =>
            Task.FromResult<IReadOnlyList<LibraryAssetDto>>(
                query.SearchText == "Unmatched"
                    ? Array.Empty<LibraryAssetDto>()
                    : library.Result.ToArray());
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(cancellationToken);
        Assert.True(await viewModel.TryApplyFilterCandidateAsync(
            LibraryQuery.Create(
                "Unmatched",
                LibraryMediaFilter.Image,
                [],
                null,
                [],
                missingAuthors: false,
                missingSeries: false,
                missingTags: false,
                LibraryDisplayNameFilter.All,
                LibrarySortField.DisplayName,
                LibrarySortDirection.Ascending),
            cancellationToken));
        Assert.Empty(viewModel.Items);
        Assert.False(viewModel.Selection.HasSelection);
        var grid = new RecordingGridSelection();
        Assert.True(LibraryProgrammaticSelection.TryCaptureOpenContext(
            viewModel,
            grid,
            userSelectionGeneration: 0,
            out EBookBookmarkSearchLibraryContext startingContext));
        Assert.True(startingContext.HasNoSelection);
        EBookBookmarkSearchLibraryContext? confirmedContext = null;

        bool opened =
            await LibraryProgrammaticSelection.OpenSearchTargetAndSynchronizeAsync(
                viewModel,
                grid,
                targetId,
                startingContext,
                currentUserSelectionGeneration: () => 0,
                isRequestCurrent: null,
                confirmSynchronizedTarget: context =>
                {
                    confirmedContext = context;
                    return true;
                },
                cancellationToken);

        Assert.True(opened);
        Assert.Equal(targetId, grid.SingleSelectedItem?.Id);
        Assert.Equal(targetId, viewModel.SelectedItem?.Id);
        Assert.Equal(targetId, viewModel.Selection.SingleSelectedItem?.Id);
        Assert.Equal(targetId, viewModel.Inspector.AssetId);
        Assert.NotNull(confirmedContext);
        Assert.Equal(
            targetId,
            confirmedContext.Value.SingleSelectedAssetId);
        Assert.True(LibraryProgrammaticSelection.TryCaptureOpenContext(
            viewModel,
            grid,
            0,
            out _));
        LibraryQuery applied = viewModel.Filter.AppliedQuery;
        Assert.Null(applied.SearchText);
        Assert.Equal(LibraryMediaFilter.All, applied.Media);
        Assert.Equal(LibrarySortField.DisplayName, applied.SortField);
        Assert.Equal(LibrarySortDirection.Ascending, applied.SortDirection);
        Assert.Equal(string.Empty, viewModel.SearchText);
    }

    [Fact]
    public async Task Bookmark_target_open_from_empty_selection_rejects_selection_before_navigation()
    {
        Guid firstId =
            Guid.Parse("8c100000-1000-4000-8000-000000000011");
        Guid targetId =
            Guid.Parse("8c100000-1000-4000-8000-000000000012");
        RecordingLibraryQueryService library = EbookLibrary(
            (firstId, "First", 0),
            (targetId, "Target", 1));
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(cancellationToken);
        var grid = new RecordingGridSelection();
        Assert.True(LibraryProgrammaticSelection.TryCaptureOpenContext(
            viewModel,
            grid,
            userSelectionGeneration: 0,
            out EBookBookmarkSearchLibraryContext startingContext));
        LibraryCardViewModel first = viewModel.Items.Single(
            item => item.Id == firstId);
        grid.SelectOnly([first]);
        viewModel.ReplaceSelectionFromGrid([first]);
        await viewModel.SelectAsync(first, cancellationToken);
        long userSelectionGeneration = 1;
        int searchCalls = library.SearchCallCount;

        bool opened =
            await LibraryProgrammaticSelection.OpenSearchTargetAndSynchronizeAsync(
                viewModel,
                grid,
                targetId,
                startingContext,
                currentUserSelectionGeneration:
                    () => userSelectionGeneration,
                isRequestCurrent: null,
                confirmSynchronizedTarget: null,
                cancellationToken);

        Assert.False(opened);
        Assert.Equal(searchCalls, library.SearchCallCount);
        Assert.Same(first, grid.SingleSelectedItem);
        Assert.Equal(firstId, viewModel.SelectedItem?.Id);
        Assert.Equal(firstId, viewModel.Inspector.AssetId);
    }

    [Fact]
    public async Task Bookmark_target_open_can_replace_selected_non_ebook()
    {
        Guid audioId =
            Guid.Parse("8c100000-1000-4000-8000-000000000016");
        Guid targetId =
            Guid.Parse("8c100000-1000-4000-8000-000000000017");
        RecordingLibraryQueryService library = EbookLibrary(
            (targetId, "Target", 1));
        library.Result.Insert(0, new LibraryAssetDto(
            audioId,
            "audio.wav",
            "Selected audio",
            MediaKind.Audio,
            DateTimeOffset.Parse("2026-12-03T08:59:00Z"),
            MetadataVersion: 3,
            LifecycleVersion: 1,
            LifecycleState: LibraryLifecycleState.Active));
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel audio = viewModel.Items.Single(
            item => item.Id == audioId);
        var grid = new RecordingGridSelection(audio);
        viewModel.ReplaceSelectionFromGrid([audio]);
        await viewModel.SelectAsync(audio, cancellationToken);
        Assert.True(LibraryProgrammaticSelection.TryCaptureOpenContext(
            viewModel,
            grid,
            userSelectionGeneration: 0,
            out EBookBookmarkSearchLibraryContext startingContext));
        Assert.Equal(audioId, startingContext.SingleSelectedAssetId);

        bool opened =
            await LibraryProgrammaticSelection.OpenSearchTargetAndSynchronizeAsync(
                viewModel,
                grid,
                targetId,
                startingContext,
                currentUserSelectionGeneration: () => 0,
                isRequestCurrent: null,
                confirmSynchronizedTarget: null,
                cancellationToken);

        Assert.True(opened);
        Assert.Equal(targetId, grid.SingleSelectedItem?.Id);
        Assert.Equal(targetId, viewModel.SelectedItem?.Id);
        Assert.Equal(targetId, viewModel.Inspector.AssetId);
        Assert.Equal(MediaKind.EBook, viewModel.Inspector.MediaKind);
    }

    [Fact]
    public async Task Bookmark_target_open_user_selection_during_navigation_cannot_be_overwritten()
    {
        Guid firstId =
            Guid.Parse("8c100000-1000-4000-8000-000000000021");
        Guid targetId =
            Guid.Parse("8c100000-1000-4000-8000-000000000022");
        Guid thirdId =
            Guid.Parse("8c100000-1000-4000-8000-000000000023");
        RecordingLibraryQueryService library = EbookLibrary(
            (firstId, "First", 0),
            (targetId, "Target", 1),
            (thirdId, "Third", 2));
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(cancellationToken);
        var grid = new RecordingGridSelection();
        Assert.True(LibraryProgrammaticSelection.TryCaptureOpenContext(
            viewModel,
            grid,
            userSelectionGeneration: 0,
            out EBookBookmarkSearchLibraryContext startingContext));
        library.BlockNextDetails(targetId);
        long userSelectionGeneration = 0;

        Task<bool> opening =
            LibraryProgrammaticSelection.OpenSearchTargetAndSynchronizeAsync(
                viewModel,
                grid,
                targetId,
                startingContext,
                currentUserSelectionGeneration:
                    () => userSelectionGeneration,
                isRequestCurrent: null,
                confirmSynchronizedTarget: null,
                cancellationToken);
        await library.BlockedDetailsStarted.WaitAsync(cancellationToken);
        Assert.Equal(targetId, viewModel.SelectedItem?.Id);

        LibraryCardViewModel third = viewModel.Items.Single(
            item => item.Id == thirdId);
        userSelectionGeneration++;
        grid.SelectOnly([third]);
        viewModel.ReplaceSelectionFromGrid([third]);
        library.ReleaseBlockedDetails();

        Assert.False(await opening.WaitAsync(cancellationToken));
        Assert.Same(third, grid.SingleSelectedItem);
        Assert.Equal(thirdId, viewModel.SelectedItem?.Id);
        await viewModel.SelectAsync(third, cancellationToken);
        Assert.Equal(thirdId, viewModel.Inspector.AssetId);
    }

    [Fact]
    public async Task Bookmark_target_open_rejects_user_clear_during_navigation()
    {
        Guid firstId =
            Guid.Parse("8c100000-1000-4000-8000-000000000031");
        Guid targetId =
            Guid.Parse("8c100000-1000-4000-8000-000000000032");
        Guid thirdId =
            Guid.Parse("8c100000-1000-4000-8000-000000000033");
        RecordingLibraryQueryService library = EbookLibrary(
            (firstId, "First", 0),
            (targetId, "Target", 1),
            (thirdId, "Third", 2));
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel first = viewModel.Items.Single(
            item => item.Id == firstId);
        var grid = new RecordingGridSelection(first);
        viewModel.ReplaceSelectionFromGrid([first]);
        await viewModel.SelectAsync(first, cancellationToken);
        Assert.True(LibraryProgrammaticSelection.TryCaptureOpenContext(
            viewModel,
            grid,
            userSelectionGeneration: 0,
            out EBookBookmarkSearchLibraryContext startingContext));
        library.BlockNextDetails(targetId);
        long userSelectionGeneration = 0;

        Task<bool> opening =
            LibraryProgrammaticSelection.OpenSearchTargetAndSynchronizeAsync(
                viewModel,
                grid,
                targetId,
                startingContext,
                currentUserSelectionGeneration:
                    () => userSelectionGeneration,
                isRequestCurrent: null,
                confirmSynchronizedTarget: null,
                cancellationToken);
        await library.BlockedDetailsStarted.WaitAsync(cancellationToken);
        Assert.Equal(targetId, viewModel.SelectedItem?.Id);

        userSelectionGeneration++;
        grid.SelectOnly([]);
        viewModel.ReplaceSelectionFromGrid([]);
        library.ReleaseBlockedDetails();

        Assert.False(await opening.WaitAsync(cancellationToken));
        Assert.Equal(0, grid.SelectedCount);
        Assert.Null(viewModel.SelectedItem);
        await viewModel.SelectAsync(null, cancellationToken);
        Assert.Null(viewModel.Inspector.AssetId);
    }

    [Fact]
    public async Task Bookmark_target_open_same_id_aba_during_navigation_is_rejected()
    {
        Guid firstId =
            Guid.Parse("8c100000-1000-4000-8000-000000000041");
        Guid targetId =
            Guid.Parse("8c100000-1000-4000-8000-000000000042");
        Guid thirdId =
            Guid.Parse("8c100000-1000-4000-8000-000000000043");
        RecordingLibraryQueryService library = EbookLibrary(
            (firstId, "First", 0),
            (targetId, "Target", 1),
            (thirdId, "Third", 2));
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel first = viewModel.Items.Single(
            item => item.Id == firstId);
        LibraryCardViewModel third = viewModel.Items.Single(
            item => item.Id == thirdId);
        var grid = new RecordingGridSelection(first);
        viewModel.ReplaceSelectionFromGrid([first]);
        await viewModel.SelectAsync(first, cancellationToken);
        Assert.True(LibraryProgrammaticSelection.TryCaptureOpenContext(
            viewModel,
            grid,
            userSelectionGeneration: 0,
            out EBookBookmarkSearchLibraryContext startingContext));
        library.BlockNextDetails(targetId);
        long userSelectionGeneration = 0;

        Task<bool> opening =
            LibraryProgrammaticSelection.OpenSearchTargetAndSynchronizeAsync(
                viewModel,
                grid,
                targetId,
                startingContext,
                currentUserSelectionGeneration:
                    () => userSelectionGeneration,
                isRequestCurrent: null,
                confirmSynchronizedTarget: null,
                cancellationToken);
        await library.BlockedDetailsStarted.WaitAsync(cancellationToken);

        userSelectionGeneration++;
        grid.SelectOnly([third]);
        viewModel.ReplaceSelectionFromGrid([third]);
        userSelectionGeneration++;
        grid.SelectOnly([first]);
        viewModel.ReplaceSelectionFromGrid([first]);
        library.ReleaseBlockedDetails();

        Assert.False(await opening.WaitAsync(cancellationToken));
        Assert.Equal(2, userSelectionGeneration);
        Assert.Same(first, grid.SingleSelectedItem);
        Assert.Equal(firstId, viewModel.SelectedItem?.Id);
        await viewModel.SelectAsync(first, cancellationToken);
        Assert.Equal(firstId, viewModel.Inspector.AssetId);
        Assert.NotEqual(targetId, viewModel.SelectedItem?.Id);
    }

    [Fact]
    public async Task Bookmark_target_open_rejects_batch_selection_context_without_navigation()
    {
        Guid firstId =
            Guid.Parse("8c100000-1000-4000-8000-000000000051");
        Guid secondId =
            Guid.Parse("8c100000-1000-4000-8000-000000000052");
        RecordingLibraryQueryService library = EbookLibrary(
            (firstId, "First", 0),
            (secondId, "Second", 1));
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel first = viewModel.Items.Single(
            item => item.Id == firstId);
        LibraryCardViewModel second = viewModel.Items.Single(
            item => item.Id == secondId);
        var grid = new RecordingGridSelection(first, second);
        viewModel.ReplaceSelectionFromGrid([first, second]);

        Assert.True(LibraryProgrammaticSelection.TryCaptureOpenContext(
            viewModel,
            grid,
            userSelectionGeneration: 0,
            out EBookBookmarkSearchLibraryContext startingContext));
        Assert.True(startingContext.IsBatchSelection);
        int searchCalls = library.SearchCallCount;

        bool opened =
            await LibraryProgrammaticSelection.OpenSearchTargetAndSynchronizeAsync(
                viewModel,
                grid,
                firstId,
                startingContext,
                currentUserSelectionGeneration: () => 0,
                isRequestCurrent: null,
                confirmSynchronizedTarget: null,
                cancellationToken);

        Assert.False(opened);
        Assert.Equal(searchCalls, library.SearchCallCount);
        Assert.Equal(2, grid.SelectedCount);
        Assert.Equal(2, viewModel.Selection.SelectedCount);
        Assert.Null(viewModel.SelectedItem);
    }

    [Fact]
    public async Task Bookmark_search_open_request_drives_exact_target_selection()
    {
        Guid firstId =
            Guid.Parse("8c100000-1000-4000-8000-000000000061");
        Guid targetId =
            Guid.Parse("8c100000-1000-4000-8000-000000000062");
        Guid bookmarkId =
            Guid.Parse("8c100000-1000-4000-8000-000000000063");
        RecordingLibraryQueryService library = EbookLibrary(
            (firstId, "First", 0),
            (targetId, "Target", 1));
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(cancellationToken);
        var searchSource = new FixedBookmarkSearch(
            BookmarkHit(
                targetId,
                "Target",
                bookmarkId,
                "Shared marker"));
        var search = new EBookBookmarkSearchViewModel(
            searchSource,
            new UnavailableBookmarkSelectionPreview(),
            UiStringTestData.FromResources("en-US"))
        {
            Query = "Shared"
        };
        search.Expand();
        await search.SearchCommand.ExecuteAsync(null);
        EBookBookmarkSearchHitViewModel hit = Assert.Single(search.Results);
        var grid = new RecordingGridSelection();
        Assert.True(LibraryProgrammaticSelection.TryCaptureOpenContext(
            viewModel,
            grid,
            userSelectionGeneration: 0,
            out EBookBookmarkSearchLibraryContext startingContext));
        EBookBookmarkSearchOpenStart start = search.TryBeginOpen(
            hit,
            startingContext,
            cancellationToken);
        Assert.True(start.Succeeded);
        EBookBookmarkSearchOpenRequest request = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(start.Request);
        try
        {
            Assert.True(await search.RevalidateOpenRequestAsync(
                request,
                startingContext,
                request.SearchToken));
            Assert.True(search.TryPrepareTargetSelection(
                request,
                startingContext));
            bool confirmed = false;
            bool opened =
                await LibraryProgrammaticSelection.OpenSearchTargetAndSynchronizeAsync(
                    viewModel,
                    grid,
                    targetId,
                    startingContext,
                    currentUserSelectionGeneration: () => 0,
                    isRequestCurrent:
                        () => !request.SearchToken.IsCancellationRequested,
                    confirmSynchronizedTarget: context =>
                    {
                        confirmed = search.TryConfirmTargetSelection(
                            request,
                            context);
                        return confirmed;
                    },
                    cancellationToken);

            Assert.True(opened);
            Assert.True(confirmed);
            Assert.Equal(targetId, grid.SingleSelectedItem?.Id);
            Assert.Equal(targetId, viewModel.SelectedItem?.Id);
            Assert.Equal(targetId, viewModel.Inspector.AssetId);
            Assert.True(LibraryProgrammaticSelection.TryCaptureOpenContext(
                viewModel,
                grid,
                userSelectionGeneration: 0,
                out EBookBookmarkSearchLibraryContext targetContext));
            Assert.True(search.TryBeginReaderOpen(
                request,
                targetContext,
                out CancellationToken readerToken));
            Assert.False(readerToken.IsCancellationRequested);
            Assert.True(search.TryReportOpened(
                request,
                bookmarkApplied: true));
            Assert.Contains(
                "Opened the selected bookmark",
                search.StatusText,
                StringComparison.Ordinal);
        }
        finally
        {
            search.EndOpen(request);
        }
    }

    [Fact]
    public async Task Bookmark_search_open_request_rejects_batch_context()
    {
        Guid firstId =
            Guid.Parse("8c100000-1000-4000-8000-000000000071");
        Guid secondId =
            Guid.Parse("8c100000-1000-4000-8000-000000000072");
        Guid bookmarkId =
            Guid.Parse("8c100000-1000-4000-8000-000000000073");
        RecordingLibraryQueryService library = EbookLibrary(
            (firstId, "First", 0),
            (secondId, "Second", 1));
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel first = viewModel.Items.Single(
            item => item.Id == firstId);
        LibraryCardViewModel second = viewModel.Items.Single(
            item => item.Id == secondId);
        var grid = new RecordingGridSelection(first, second);
        viewModel.ReplaceSelectionFromGrid([first, second]);
        Assert.True(LibraryProgrammaticSelection.TryCaptureOpenContext(
            viewModel,
            grid,
            userSelectionGeneration: 0,
            out EBookBookmarkSearchLibraryContext batchContext));
        var search = new EBookBookmarkSearchViewModel(
            new FixedBookmarkSearch(
                BookmarkHit(
                    firstId,
                    "First",
                    bookmarkId,
                    "Shared marker")),
            new UnavailableBookmarkSelectionPreview(),
            UiStringTestData.FromResources("en-US"))
        {
            Query = "Shared"
        };
        search.Expand();
        await search.SearchCommand.ExecuteAsync(null);
        EBookBookmarkSearchHitViewModel hit = Assert.Single(search.Results);

        EBookBookmarkSearchOpenStart start = search.TryBeginOpen(
            hit,
            batchContext,
            cancellationToken);

        Assert.Equal(
            EBookBookmarkSearchOpenStartStatus.BatchSelectionUnsupported,
            start.Status);
        Assert.Null(start.Request);
        Assert.Equal(2, grid.SelectedCount);
        Assert.Null(grid.SingleSelectedItem);
        Assert.Equal(2, viewModel.Selection.SelectedCount);
        Assert.Null(viewModel.SelectedItem);
    }

    [Fact]
    public async Task Bookmark_search_open_request_is_single_flight_and_context_or_panel_changes_cancel_it()
    {
        Guid targetId =
            Guid.Parse("8c100000-1000-4000-8000-000000000081");
        Guid otherId =
            Guid.Parse("8c100000-1000-4000-8000-000000000082");
        Guid bookmarkId =
            Guid.Parse("8c100000-1000-4000-8000-000000000083");
        var search = new EBookBookmarkSearchViewModel(
            new FixedBookmarkSearch(
                BookmarkHit(
                    targetId,
                    "Target",
                    bookmarkId,
                    "Shared marker")),
            new UnavailableBookmarkSelectionPreview(),
            UiStringTestData.FromResources("en-US"))
        {
            Query = "Shared"
        };
        search.Expand();
        await search.SearchCommand.ExecuteAsync(null);
        EBookBookmarkSearchHitViewModel hit = Assert.Single(search.Results);
        var startingContext = new EBookBookmarkSearchLibraryContext(
            SelectedCount: 0,
            SingleSelectedAssetId: null,
            UserSelectionGeneration: 4);
        EBookBookmarkSearchOpenStart first = search.TryBeginOpen(
            hit,
            startingContext,
            TestContext.Current.CancellationToken);
        Assert.True(first.Succeeded);
        EBookBookmarkSearchOpenRequest request = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(first.Request);
        try
        {
            EBookBookmarkSearchOpenStart duplicate = search.TryBeginOpen(
                hit,
                startingContext,
                TestContext.Current.CancellationToken);
            Assert.Equal(
                EBookBookmarkSearchOpenStartStatus.AlreadyOpening,
                duplicate.Status);
            Assert.False(request.SearchToken.IsCancellationRequested);

            search.UpdateLibraryContext(new EBookBookmarkSearchLibraryContext(
                SelectedCount: 1,
                SingleSelectedAssetId: otherId,
                UserSelectionGeneration: 4));
            Assert.True(request.SearchToken.IsCancellationRequested);
        }
        finally
        {
            search.EndOpen(request);
        }

        search.Query = "Other";
        EBookBookmarkSearchOpenStart stale = search.TryBeginOpen(
            hit,
            startingContext,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            EBookBookmarkSearchOpenStartStatus.HitUnavailable,
            stale.Status);

        search.Query = "Shared";
        await search.SearchCommand.ExecuteAsync(null);
        EBookBookmarkSearchHitViewModel current =
            Assert.Single(search.Results);
        EBookBookmarkSearchOpenStart collapsed = search.TryBeginOpen(
            current,
            startingContext,
            TestContext.Current.CancellationToken);
        Assert.True(collapsed.Succeeded);
        EBookBookmarkSearchOpenRequest collapsedRequest = Assert.IsType<
            EBookBookmarkSearchOpenRequest>(collapsed.Request);
        try
        {
            search.Collapse();
            Assert.False(search.IsExpanded);
            Assert.True(collapsedRequest.SearchToken.IsCancellationRequested);
            EBookBookmarkSearchOpenStart afterCollapse = search.TryBeginOpen(
                current,
                startingContext,
                TestContext.Current.CancellationToken);
            Assert.Equal(
                EBookBookmarkSearchOpenStartStatus.PanelCollapsed,
                afterCollapse.Status);
        }
        finally
        {
            search.EndOpen(collapsedRequest);
        }
    }

    [Fact]
    public async Task Bookmark_target_open_does_not_replace_an_intervening_selection()
    {
        Guid firstId =
            Guid.Parse("84848484-8484-4484-8484-848484848484");
        Guid secondId =
            Guid.Parse("85858585-8585-4585-8585-858585858585");
        Guid thirdId =
            Guid.Parse("86868686-8686-4686-8686-868686868686");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        foreach ((Guid id, string name, int minute) in new[]
        {
            (firstId, "First", 0),
            (secondId, "Second", 1),
            (thirdId, "Third", 2)
        })
        {
            library.Result.Add(new LibraryAssetDto(
                id,
                name.ToLowerInvariant() + ".pdf",
                name,
                MediaKind.EBook,
                DateTimeOffset.Parse("2026-12-03T09:00:00Z")
                    .AddMinutes(minute),
                MetadataVersion: 3,
                LifecycleVersion: 1,
                LifecycleState: LibraryLifecycleState.Active));
        }

        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel second = viewModel.Items.Single(
            item => item.Id == secondId);
        LibraryCardViewModel third = viewModel.Items.Single(
            item => item.Id == thirdId);
        var grid = new RecordingGridSelection(second);
        viewModel.ReplaceSelectionFromGrid([second]);
        await viewModel.SelectAsync(second, cancellationToken);
        Assert.True(LibraryProgrammaticSelection.TryCaptureOpenContext(
            viewModel,
            grid,
            userSelectionGeneration: 0,
            out EBookBookmarkSearchLibraryContext startingContext));

        viewModel.ReplaceSelectionFromGrid([third]);
        grid.SelectOnly([third]);
        await viewModel.SelectAsync(third, cancellationToken);

        bool opened =
            await LibraryProgrammaticSelection.OpenSearchTargetAndSynchronizeAsync(
                viewModel,
                grid,
                firstId,
                startingContext,
                currentUserSelectionGeneration: () => 0,
                isRequestCurrent: null,
                confirmSynchronizedTarget: null,
                cancellationToken);

        Assert.False(opened);
        Assert.Equal(thirdId, grid.SingleSelectedItem?.Id);
        Assert.Equal(thirdId, viewModel.SelectedItem?.Id);
        Assert.Equal(thirdId, viewModel.Inspector.AssetId);
    }

    [Fact]
    public async Task User_selection_during_target_reload_cannot_be_overwritten()
    {
        Guid firstId =
            Guid.Parse("89898989-8989-4989-8989-898989898989");
        Guid secondId =
            Guid.Parse("8a8a8a8a-8a8a-4a8a-8a8a-8a8a8a8a8a8a");
        Guid thirdId =
            Guid.Parse("8b8b8b8b-8b8b-4b8b-8b8b-8b8b8b8b8b8b");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        foreach ((Guid id, string name, int minute) in new[]
        {
            (firstId, "First", 0),
            (secondId, "Second", 1),
            (thirdId, "Third", 2)
        })
        {
            library.Result.Add(new LibraryAssetDto(
                id,
                name.ToLowerInvariant() + ".pdf",
                name,
                MediaKind.EBook,
                DateTimeOffset.Parse("2026-12-03T09:20:00Z")
                    .AddMinutes(minute),
                MetadataVersion: 3,
                LifecycleVersion: 1,
                LifecycleState: LibraryLifecycleState.Active));
        }

        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel second = viewModel.Items.Single(
            item => item.Id == secondId);
        LibraryCardViewModel third = viewModel.Items.Single(
            item => item.Id == thirdId);
        var grid = new RecordingGridSelection(second);
        viewModel.ReplaceSelectionFromGrid([second]);
        await viewModel.SelectAsync(second, cancellationToken);
        library.BlockNextDetails(firstId);
        long userSelectionGeneration = 0;
        Assert.True(LibraryProgrammaticSelection.TryCaptureOpenContext(
            viewModel,
            grid,
            userSelectionGeneration,
            out EBookBookmarkSearchLibraryContext startingContext));

        Task<bool> openTask =
            LibraryProgrammaticSelection.OpenSearchTargetAndSynchronizeAsync(
                viewModel,
                grid,
                firstId,
                startingContext,
                currentUserSelectionGeneration:
                    () => userSelectionGeneration,
                isRequestCurrent: null,
                confirmSynchronizedTarget: null,
                cancellationToken);
        await library.BlockedDetailsStarted.WaitAsync(cancellationToken);

        Assert.Equal(firstId, viewModel.SelectedItem?.Id);
        userSelectionGeneration++;
        grid.SelectOnly([third]);
        library.ReleaseBlockedDetails();

        Assert.False(await openTask.WaitAsync(cancellationToken));
        Assert.Equal(thirdId, grid.SingleSelectedItem?.Id);

        viewModel.ReplaceSelectionFromGrid([third]);
        await viewModel.SelectAsync(third, cancellationToken);

        Assert.Equal(thirdId, viewModel.SelectedItem?.Id);
        Assert.Equal(thirdId, viewModel.Inspector.AssetId);
    }

    [Fact]
    public async Task Actual_audio_asset_navigation_opens_the_exact_target()
    {
        Guid firstId =
            Guid.Parse("89898989-8989-4989-8989-898989898989");
        Guid secondId =
            Guid.Parse("8a8a8a8a-8a8a-4a8a-8a8a-8a8a8a8a8a8a");
        RecordingLibraryQueryService library = AudioLibrary(
            firstId,
            secondId);
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken token =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(token);
        var shell = new ShellViewModel(
            new FakeStartupCoordinator());
        SearchNavigationAdapter adapter =
            LibraryNavigationAdapter(viewModel, shell);

        SearchNavigationResult result =
            await adapter.OpenLibraryAssetAsync(firstId, token);

        Assert.Equal(SearchNavigationOutcome.Opened, result.Outcome);
        Assert.Equal("library", shell.SelectedPageKey);
        Assert.Equal(firstId, viewModel.SelectedItem?.Id);
        Assert.Equal(firstId, viewModel.Inspector.AssetId);
    }

    [Fact]
    public async Task Search_target_ticket_survives_same_structure_load_and_projects_current_grid_row()
    {
        Guid firstId =
            Guid.Parse("8e8e8e8e-8e8e-4e8e-8e8e-8e8e8e8e8e8e");
        Guid secondId =
            Guid.Parse("8f8f8f8f-8f8f-4f8f-8f8f-8f8f8f8f8f8f");
        RecordingLibraryQueryService library = AudioLibrary(
            firstId,
            secondId);
        library.Result[0] = library.Result[0] with
        {
            ActualFilename = "Same-Horizon-Beta.flac",
            DisplayName = "Same Horizon"
        };
        library.Result[1] = library.Result[1] with
        {
            ActualFilename = "Same-Horizon-Alpha.flac",
            DisplayName = "Same Horizon"
        };
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken token =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(token);
        LibraryCardViewModel initial = viewModel.Items.Single(
            item => item.Id == secondId);
        var grid = new RecordingGridSelection(initial);
        viewModel.ReplaceSelectionFromGrid([initial]);
        await viewModel.SelectAsync(initial, token);
        var requests =
            new List<LibraryProgrammaticSelectionRequest>();
        viewModel.ProgrammaticSelectionPublished += requests.Add;
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        SearchNavigationAdapter adapter =
            LibraryNavigationAdapter(viewModel, shell);

        SearchNavigationResult opened =
            await adapter.OpenLibraryAssetAsync(firstId, token);

        Assert.Equal(SearchNavigationOutcome.Opened, opened.Outcome);
        LibraryProgrammaticSelectionRequest request =
            Assert.Single(requests);
        Assert.Equal(firstId, request.AssetId);
        int gridItemsReplaced = 0;
        viewModel.GridItemsReplaced += (_, _) => gridItemsReplaced++;

        await viewModel.LoadAsync(token);

        Assert.Equal(0, gridItemsReplaced);
        Assert.True(
            viewModel.IsProgrammaticSelectionRequestCurrent(request));
        Assert.False(
            LibraryProgrammaticSelection.ShouldReplayGridSelection(
                hasCurrentProgrammaticSelection: true,
                legacyReplayPending: true));
        Assert.True(
            LibraryProgrammaticSelection.SynchronizePublishedSelection(
                viewModel,
                grid,
                request));
        LibraryCardViewModel target = viewModel.Items.Single(
            item => item.Id == firstId);
        Assert.Same(target, grid.SingleSelectedItem);
        Assert.Equal(firstId, viewModel.SelectedItem?.Id);
        Assert.Equal(firstId, viewModel.Selection.SingleSelectedItem?.Id);
        Assert.Equal(firstId, viewModel.Inspector.AssetId);

        await viewModel.LoadAsync(token);

        Assert.True(
            viewModel.IsProgrammaticSelectionRequestCurrent(request));
        Assert.True(
            LibraryProgrammaticSelection.SynchronizePublishedSelection(
                viewModel,
                grid,
                request));
        Assert.Same(
            viewModel.Items.Single(item => item.Id == firstId),
            grid.SingleSelectedItem);

        SearchNavigationResult reopened =
            await adapter.OpenLibraryAssetAsync(firstId, token);

        Assert.Equal(SearchNavigationOutcome.Opened, reopened.Outcome);
        Assert.Equal(2, requests.Count);
        LibraryProgrammaticSelectionRequest newerRequest = requests[1];
        Assert.Equal(firstId, newerRequest.AssetId);
        Assert.NotEqual(
            request.RequestGeneration,
            newerRequest.RequestGeneration);
        Assert.False(
            viewModel.IsProgrammaticSelectionRequestCurrent(request));
        Assert.True(
            viewModel.IsProgrammaticSelectionRequestCurrent(newerRequest));
        Assert.True(
            LibraryProgrammaticSelection.SynchronizePublishedSelection(
                viewModel,
                grid,
                newerRequest));

        LibraryCardViewModel other = viewModel.Items.Single(
            item => item.Id == secondId);
        viewModel.ReplaceSelectionFromGrid([other]);
        grid.SelectOnly([other]);
        await viewModel.SelectAsync(other, token);

        Assert.False(
            viewModel.IsProgrammaticSelectionRequestCurrent(request));
        Assert.False(
            viewModel.IsProgrammaticSelectionRequestCurrent(newerRequest));
        Assert.False(
            LibraryProgrammaticSelection.SynchronizePublishedSelection(
                viewModel,
                grid,
                request));
        Assert.Same(other, grid.SingleSelectedItem);
    }

    [Fact]
    public void Programmatic_selection_ticket_is_consumed_once_and_new_intent_replaces_it()
    {
        Guid assetId =
            Guid.Parse("92929292-9292-4292-9292-929292929292");
        var first = new LibraryProgrammaticSelectionRequest(
            assetId,
            RequestGeneration: 11,
            SelectionGeneration: 7);
        var state = new LibraryProgrammaticSelectionPresentationState();

        state.Publish(first);

        Assert.True(state.TryConsume(first));
        Assert.Null(state.Pending);
        Assert.False(state.TryConsume(first));

        state.Publish(first);
        var replacement = first with
        {
            RequestGeneration = 12
        };
        state.Publish(replacement);

        Assert.False(state.TryConsume(first));
        Assert.True(state.TryConsume(replacement));
        Assert.Null(state.Pending);
    }

    [Fact]
    public async Task Programmatic_selection_rejects_a_same_id_stale_grid_instance()
    {
        Guid assetId =
            Guid.Parse("97979797-9797-4797-9797-979797979797");
        Guid otherId =
            Guid.Parse("98989898-9898-4898-9898-989898989898");
        RecordingLibraryQueryService library = AudioLibrary(
            assetId,
            otherId);
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken token =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(token);
        LibraryCardViewModel target = viewModel.Items.Single(
            item => item.Id == assetId);
        viewModel.ReplaceSelectionFromGrid([target]);
        await viewModel.SelectAsync(target, token);
        LibraryProgrammaticSelectionRequest? request =
            await viewModel.OpenSearchTargetSelectionAsync(assetId, token);
        Assert.True(request.HasValue);
        var stale = new LibraryCardViewModel(
            library.Result.Single(item => item.Id == assetId),
            UiStringTestData.Library());
        var pinned = new PinnedGridSelection(stale);

        Assert.False(
            LibraryProgrammaticSelection.SynchronizePublishedSelection(
                viewModel,
                pinned,
                request.Value));
        Assert.Same(stale, pinned.SingleSelectedItem);

        var current = new RecordingGridSelection();
        Assert.True(
            LibraryProgrammaticSelection.SynchronizePublishedSelection(
                viewModel,
                current,
                request.Value));
        Assert.Same(
            viewModel.Items.Single(item => item.Id == assetId),
            current.SingleSelectedItem);
    }

    [Fact]
    public async Task Canceled_search_target_does_not_publish_a_grid_selection_request()
    {
        Guid firstId =
            Guid.Parse("90909090-9090-4090-9090-909090909090");
        Guid secondId =
            Guid.Parse("91919191-9191-4191-9191-919191919191");
        RecordingLibraryQueryService library = AudioLibrary(
            firstId,
            secondId);
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken token =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(token);
        LibraryCardViewModel initial = viewModel.Items.Single(
            item => item.Id == secondId);
        var grid = new RecordingGridSelection(initial);
        viewModel.ReplaceSelectionFromGrid([initial]);
        await viewModel.SelectAsync(initial, token);
        var requests =
            new List<LibraryProgrammaticSelectionRequest>();
        viewModel.ProgrammaticSelectionPublished += requests.Add;
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        SearchNavigationAdapter adapter =
            LibraryNavigationAdapter(viewModel, shell);
        library.BlockNextDetails(firstId);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            token);

        Task<SearchNavigationResult> opening =
            adapter.OpenLibraryAssetAsync(firstId, cancellation.Token);
        await library.BlockedDetailsStarted.WaitAsync(token);
        cancellation.Cancel();
        library.ReleaseBlockedDetails();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => opening);
        Assert.Empty(requests);
        Assert.Same(initial, grid.SingleSelectedItem);
        Assert.Null(viewModel.SelectedItem);
        Assert.False(viewModel.Selection.HasSelection);
    }

    [Fact]
    public async Task Superseded_library_page_navigation_does_not_publish_a_grid_request()
    {
        Guid firstId =
            Guid.Parse("93939393-9393-4393-9393-939393939393");
        Guid secondId =
            Guid.Parse("94949494-9494-4494-9494-949494949494");
        RecordingLibraryQueryService library = AudioLibrary(
            firstId,
            secondId);
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken token =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(token);
        LibraryCardViewModel initial = viewModel.Items.Single(
            item => item.Id == secondId);
        viewModel.ReplaceSelectionFromGrid([initial]);
        await viewModel.SelectAsync(initial, token);
        var requests =
            new List<LibraryProgrammaticSelectionRequest>();
        viewModel.ProgrammaticSelectionPublished += requests.Add;
        var shell = new ShellViewModel(new FakeStartupCoordinator());
        SearchNavigationAdapter adapter =
            LibraryNavigationAdapter(viewModel, shell);
        library.BlockNextDetails(firstId);

        Task<SearchNavigationResult> oldLibraryNavigation =
            adapter.OpenLibraryAssetAsync(firstId, token);
        await library.BlockedDetailsStarted.WaitAsync(token);
        Task<SearchNavigationResult> newerSearchNavigation =
            adapter.OpenSearchPageAsync(token);
        library.ReleaseBlockedDetails();

        SearchNavigationResult oldResult =
            await oldLibraryNavigation.WaitAsync(token);
        SearchNavigationResult newerResult =
            await newerSearchNavigation.WaitAsync(token);

        Assert.Equal(SearchNavigationOutcome.Superseded, oldResult.Outcome);
        Assert.Equal(SearchNavigationOutcome.Opened, newerResult.Outcome);
        Assert.Equal("search", shell.SelectedPageKey);
        Assert.Empty(requests);
        Assert.False(viewModel.Selection.HasSelection);
        Assert.Null(viewModel.SelectedItem);
        Assert.Null(viewModel.Inspector.CurrentSelectionAssetId);
        Assert.Equal(Visibility.Visible, viewModel.EmptySelectionVisibility);
        Assert.Equal(Visibility.Collapsed, viewModel.SingleSelectionVisibility);

        await viewModel.LoadAsync(token);

        Assert.False(viewModel.Selection.HasSelection);
        Assert.Null(viewModel.SelectedItem);
        Assert.Null(viewModel.Inspector.CurrentSelectionAssetId);
        Assert.Equal(Visibility.Visible, viewModel.EmptySelectionVisibility);
        Assert.Equal(Visibility.Collapsed, viewModel.SingleSelectionVisibility);
    }

    [Fact]
    public async Task Uncommitted_selection_revert_is_bound_to_the_exact_selection_owner()
    {
        Guid firstId =
            Guid.Parse("95959595-9595-4595-9595-959595959595");
        Guid secondId =
            Guid.Parse("96969696-9696-4696-9696-969696969696");
        RecordingLibraryQueryService library = AudioLibrary(
            firstId,
            secondId);
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken token =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(token);

        LibraryCardViewModel first = viewModel.Items.Single(
            item => item.Id == firstId);
        LibraryCardViewModel second = viewModel.Items.Single(
            item => item.Id == secondId);
        viewModel.ReplaceSelectionFromGrid([first]);
        await viewModel.SelectAsync(first, token);
        LibraryProgrammaticSelectionRequest? preexistingOwner =
            await viewModel.OpenSearchTargetSelectionAsync(firstId, token);
        Assert.True(preexistingOwner.HasValue);
        Assert.False(preexistingOwner.Value.SelectionWriteOwned);
        Assert.False(
            viewModel.TryRevertProgrammaticSelection(
                preexistingOwner.Value));
        Assert.Equal(firstId, viewModel.Selection.SingleSelectedItem?.Id);
        viewModel.ClearSelection();

        LibraryProgrammaticSelectionRequest? firstOwner =
            await viewModel.OpenSearchTargetSelectionAsync(
                firstId,
                token);
        Assert.True(firstOwner.HasValue);
        viewModel.ReplaceSelectionFromGrid([first]);
        Assert.False(
            viewModel.TryRevertProgrammaticSelection(firstOwner.Value));
        Assert.Equal(firstId, viewModel.Selection.SingleSelectedItem?.Id);

        LibraryProgrammaticSelectionRequest? multiSelectOwner =
            await viewModel.OpenSearchTargetSelectionAsync(
                firstId,
                token);
        Assert.True(multiSelectOwner.HasValue);
        viewModel.ReplaceSelectionFromGrid([first, second]);
        Assert.False(
            viewModel.TryRevertProgrammaticSelection(
                multiSelectOwner.Value));
        Assert.Equal(
            new[] { firstId, secondId }.Order(),
            viewModel.Selection.SelectedIds.Order());

        LibraryProgrammaticSelectionRequest? clearedOwner =
            await viewModel.OpenSearchTargetSelectionAsync(
                firstId,
                token);
        Assert.True(clearedOwner.HasValue);
        viewModel.ClearSelection();
        Assert.False(
            viewModel.TryRevertProgrammaticSelection(clearedOwner.Value));
        Assert.False(viewModel.Selection.HasSelection);
        Assert.Null(viewModel.SelectedItem);
    }

    [Fact]
    public async Task Actual_audio_asset_navigation_cannot_overwrite_an_intervening_selection()
    {
        Guid firstId =
            Guid.Parse("8c8c8c8c-8c8c-4c8c-8c8c-8c8c8c8c8c8c");
        Guid secondId =
            Guid.Parse("8d8d8d8d-8d8d-4d8d-8d8d-8d8d8d8d8d8d");
        RecordingLibraryQueryService library = AudioLibrary(
            firstId,
            secondId);
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken token =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(token);
        var shell = new ShellViewModel(
            new FakeStartupCoordinator());
        SearchNavigationAdapter adapter =
            LibraryNavigationAdapter(viewModel, shell);
        library.BlockNextDetails(firstId);

        Task<SearchNavigationResult> opening =
            adapter.OpenLibraryAssetAsync(firstId, token);
        await library.BlockedDetailsStarted.WaitAsync(token);
        LibraryCardViewModel second = viewModel.Items.Single(
            item => item.Id == secondId);
        viewModel.ReplaceSelectionFromGrid([second]);
        library.ReleaseBlockedDetails();

        SearchNavigationResult result =
            await opening.WaitAsync(token);

        Assert.Equal(
            SearchNavigationOutcome.TargetMissing,
            result.Outcome);
        Assert.Equal("inbox", shell.SelectedPageKey);
        Assert.Equal(secondId, viewModel.SelectedItem?.Id);
        Assert.NotEqual(firstId, viewModel.Inspector.AssetId);
    }

    [Fact]
    public async Task Unavailable_bookmark_target_keeps_the_existing_grid_selection()
    {
        Guid selectedId =
            Guid.Parse("87878787-8787-4787-8787-878787878787");
        Guid missingId =
            Guid.Parse("88888888-8888-4888-8888-888888888888");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            selectedId,
            "available.pdf",
            "Available",
            MediaKind.EBook,
            DateTimeOffset.Parse("2026-12-03T09:10:00Z"),
            MetadataVersion: 3,
            LifecycleVersion: 1,
            LifecycleState: LibraryLifecycleState.Active));
        LibraryViewModel viewModel = CreateViewModel(library);
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await viewModel.LoadAsync(cancellationToken);
        LibraryCardViewModel selected = Assert.Single(viewModel.Items);
        var grid = new RecordingGridSelection(selected);
        viewModel.ReplaceSelectionFromGrid([selected]);
        await viewModel.SelectAsync(selected, cancellationToken);
        Assert.True(LibraryProgrammaticSelection.TryCaptureOpenContext(
            viewModel,
            grid,
            userSelectionGeneration: 0,
            out EBookBookmarkSearchLibraryContext startingContext));

        bool opened =
            await LibraryProgrammaticSelection.OpenSearchTargetAndSynchronizeAsync(
                viewModel,
                grid,
                missingId,
                startingContext,
                currentUserSelectionGeneration: () => 0,
                isRequestCurrent: null,
                confirmSynchronizedTarget: null,
                cancellationToken);

        Assert.False(opened);
        Assert.Equal(selectedId, grid.SingleSelectedItem?.Id);
        Assert.Equal(selectedId, viewModel.SelectedItem?.Id);
        Assert.Equal(selectedId, viewModel.Inspector.AssetId);
    }

    [Fact]
    public async Task Superseded_bookmark_open_is_closed_and_not_reported()
    {
        Guid assetId =
            Guid.Parse("83838383-8383-4383-8383-838383838383");
        var ticket = new EBookReaderOpenTicket(assetId, 17);
        foreach (bool isTargetCurrent in new[] { true, false })
        {
            int closeCount = 0;
            int reportCount = 0;
            EBookBookmarkOpenAcceptance superseded =
                await LibraryProgrammaticSelection.CompleteOpenedResultAsync(
                    EBookReaderBookmarkOpenResult.Superseded(ticket),
                    isTargetCurrent,
                    closeIfCurrent: () =>
                    {
                        closeCount++;
                        return Task.CompletedTask;
                    },
                    reportOpened: _ => reportCount++);

            Assert.True(superseded.ShouldClose);
            Assert.False(superseded.Succeeded);
            Assert.False(superseded.ShouldReportOpened);
            Assert.Equal(1, closeCount);
            Assert.Equal(0, reportCount);
        }
    }

    [Fact]
    public async Task Opened_bookmark_statuses_are_accepted_only_for_a_current_target()
    {
        Guid assetId =
            Guid.Parse("84848484-8484-4484-8484-848484848484");
        var ticket = new EBookReaderOpenTicket(assetId, 23);
        foreach (EBookReaderBookmarkOpenStatus status in new[]
                 {
                     EBookReaderBookmarkOpenStatus.OpenedBook,
                     EBookReaderBookmarkOpenStatus.OpenedBookmark
                 })
        {
            var result = new EBookReaderBookmarkOpenResult(
                ticket,
                status,
                BookmarkApplied: status
                    == EBookReaderBookmarkOpenStatus.OpenedBookmark);
            int currentCloseCount = 0;
            int currentReportCount = 0;
            EBookBookmarkOpenAcceptance current =
                await LibraryProgrammaticSelection.CompleteOpenedResultAsync(
                    result,
                    isTargetCurrent: true,
                    closeIfCurrent: () =>
                    {
                        currentCloseCount++;
                        return Task.CompletedTask;
                    },
                    reportOpened: _ => currentReportCount++);
            Assert.False(current.ShouldClose);
            Assert.True(current.Succeeded);
            Assert.True(current.ShouldReportOpened);
            Assert.Equal(0, currentCloseCount);
            Assert.Equal(1, currentReportCount);

            int staleCloseCount = 0;
            int staleReportCount = 0;
            EBookBookmarkOpenAcceptance stale =
                await LibraryProgrammaticSelection.CompleteOpenedResultAsync(
                    result,
                    isTargetCurrent: false,
                    closeIfCurrent: () =>
                    {
                        staleCloseCount++;
                        return Task.CompletedTask;
                    },
                    reportOpened: _ => staleReportCount++);
            Assert.True(stale.ShouldClose);
            Assert.False(stale.Succeeded);
            Assert.False(stale.ShouldReportOpened);
            Assert.Equal(1, staleCloseCount);
            Assert.Equal(0, staleReportCount);
        }
    }

    [Fact]
    public async Task Taxonomy_listing_applies_exact_active_filter_and_clears_unrelated_filters()
    {
        var library = new RecordingLibraryQueryService();
        LibraryViewModel viewModel = CreateViewModel(library);
        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        Guid oldAuthor = Guid.NewGuid();
        Guid oldTag = Guid.NewGuid();
        viewModel.Filter.SetAppliedQuery(LibraryQuery.Create(
            "old-search",
            LibraryMediaFilter.Video,
            [oldAuthor],
            null,
            [oldTag],
            false,
            true,
            false,
            LibraryDisplayNameFilter.Customized,
            LibrarySortField.ActualFilename,
            LibrarySortDirection.Ascending,
            LibraryLifecycleState.Archived,
            LibraryReadingProgressFilter.InProgress,
            LibraryFavoriteFilter.All,
            LibrarySearchScope.NamesAndMusicTags));
        Guid authorId = Guid.NewGuid();
        Guid seriesId = Guid.NewGuid();
        Guid tagId = Guid.NewGuid();

        await viewModel.OpenTaxonomyListingAsync(
            TaxonomyKind.Author,
            authorId,
            "Actual Author",
            TestContext.Current.CancellationToken);

        Assert.NotNull(library.LastQuery);
        Assert.Null(library.LastQuery.SearchText);
        Assert.Equal(LibraryMediaFilter.All, library.LastQuery.Media);
        Assert.Equal([authorId], library.LastQuery.AuthorIds);
        Assert.Null(library.LastQuery.SeriesId);
        Assert.Empty(library.LastQuery.TagIds);
        Assert.False(library.LastQuery.MissingAuthors);
        Assert.False(library.LastQuery.MissingSeries);
        Assert.False(library.LastQuery.MissingTags);
        Assert.Equal(
            LibraryDisplayNameFilter.All,
            library.LastQuery.DisplayName);
        Assert.Equal(
            LibraryLifecycleState.Active,
            library.LastQuery.LifecycleState);
        Assert.Equal(
            LibraryReadingProgressFilter.All,
            library.LastQuery.ReadingProgress);
        Assert.Equal(
            LibraryFavoriteFilter.All,
            library.LastQuery.FavoriteFilter);
        Assert.Equal(LibrarySearchScope.Names, library.LastQuery.SearchScope);
        Assert.Equal(LibrarySortField.ActualFilename, library.LastQuery.SortField);
        Assert.Equal(LibrarySortDirection.Ascending, library.LastQuery.SortDirection);
        LibraryFilterChipViewModel authorChip =
            Assert.Single(viewModel.Filter.ActiveChips);
        Assert.Equal("作者：Actual Author", authorChip.Label);
        Assert.Equal(string.Empty, viewModel.SearchText);

        await viewModel.OpenTaxonomyListingAsync(
            TaxonomyKind.Series,
            seriesId,
            "Actual Series",
            TestContext.Current.CancellationToken);
        Assert.Empty(library.LastQuery.AuthorIds);
        Assert.Equal(seriesId, library.LastQuery.SeriesId);
        Assert.Empty(library.LastQuery.TagIds);
        LibraryFilterChipViewModel seriesChip =
            Assert.Single(viewModel.Filter.ActiveChips);
        Assert.Equal("系列：Actual Series", seriesChip.Label);

        library.SearchHandler = (query, _) => Task.FromResult<
            IReadOnlyList<LibraryAssetDto>>(
            query.TagIds.Contains(tagId)
                ? []
                : library.Result.ToArray());
        await viewModel.OpenTaxonomyListingAsync(
            TaxonomyKind.Tag,
            tagId,
            "Actual Tag",
            TestContext.Current.CancellationToken);
        Assert.Empty(library.LastQuery.AuthorIds);
        Assert.Null(library.LastQuery.SeriesId);
        Assert.Equal([tagId], library.LastQuery.TagIds);
        Assert.Empty(viewModel.Items);
        LibraryFilterChipViewModel tagChip =
            Assert.Single(viewModel.Filter.ActiveChips);
        Assert.Equal($"tag:{tagId:N}", tagChip.Key);
        Assert.Equal("标签：Actual Tag", tagChip.Label);

        Assert.True(await viewModel.TryApplyFilterCandidateAsync(
            viewModel.Filter.BuildQueryWithoutChip(tagChip.Key),
            TestContext.Current.CancellationToken));
        Assert.Empty(viewModel.Filter.AppliedQuery.TagIds);
        Assert.Empty(viewModel.Filter.ActiveChips);
        Assert.Equal(2, viewModel.Items.Count);
    }

    [Fact]
    public async Task Taxonomy_listing_cancellation_before_load_does_not_apply_filter()
    {
        var library = new RecordingLibraryQueryService();
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        library.SearchHandler = async (query, cancellationToken) =>
        {
            _ = query;
            started.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return library.Result.ToArray();
        };
        LibraryViewModel viewModel = CreateViewModel(library);
        using var cancellation = new CancellationTokenSource();
        Task opening = viewModel.OpenTaxonomyListingAsync(
            TaxonomyKind.Author,
            Guid.NewGuid(),
            "Actual Author",
            cancellation.Token);
        await started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        cancellation.Cancel();
        release.TrySetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => opening);

        Assert.Empty(viewModel.Filter.AppliedQuery.AuthorIds);
        Assert.Equal(LibraryMediaFilter.All, viewModel.Filter.AppliedQuery.Media);
        Assert.Null(viewModel.Filter.AppliedQuery.SearchText);
        Assert.Empty(viewModel.Filter.ActiveChips);
    }

    [Fact]
    public async Task Taxonomy_listing_does_not_apply_after_navigation_became_stale()
    {
        var library = new RecordingLibraryQueryService();
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        library.SearchHandler = async (query, cancellationToken) =>
        {
            _ = query;
            started.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return library.Result.ToArray();
        };
        LibraryViewModel viewModel = CreateViewModel(library);
        bool isNavigationCurrent = true;

        Task opening = viewModel.OpenTaxonomyListingAsync(
            TaxonomyKind.Author,
            Guid.NewGuid(),
            "Actual Author",
            () => isNavigationCurrent,
            TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(
            TestContext.Current.CancellationToken);
        isNavigationCurrent = false;
        release.TrySetResult();

        await Assert.ThrowsAsync<InvalidOperationException>(() => opening);
        Assert.Empty(viewModel.Filter.AppliedQuery.AuthorIds);
        Assert.Empty(viewModel.Filter.ActiveChips);
    }

    private static LibraryCardViewModel SummaryCard(MediaKind kind) =>
        new(new LibraryAssetDto(
            Guid.NewGuid(),
            kind == MediaKind.Image ? "image.jpg" : "video.mp4",
            "Asset",
            kind,
            DateTimeOffset.Parse("2026-08-26T00:00:00Z")),
            UiStringTestData.Library());

    private static ExplicitComicFolderPreview DirectoryPreview()
    {
        string sha = new('D', 64);
        return new ExplicitComicFolderPreview(
            @"C:\Comics\Volume One",
            "Volume One",
            ComicSourceManifest.FromDirectory(
                [new ComicDirectoryFile("1.png", 3, sha)],
                [],
                [
                    new ComicContentPage(
                        ComicDirectoryIdentity.PageId("1.png", sha),
                        "1.png",
                        0,
                        ComicImageFormat.Png,
                        3,
                        sha,
                        1,
                        1,
                        null)
                ]),
            "review-fingerprint",
            DateTimeOffset.Parse("2026-10-26T12:00:00Z"),
            TargetAvailable: true);
    }

    private static LibraryViewModel CreateViewModel(
        ILibraryQueryService library,
        ILibraryMissingRecordService? missingRecords = null,
        IAssetRevealService? reveal = null,
        ILibrarySortPreferenceService? sortPreferences = null,
        IMetadataEditorService? metadataService = null,
        ILibraryBatchEditDialogService? dialog = null,
        ILibraryMissingRecordDialogService? missingDialog = null,
        ILibraryBatchEditorService? batchEditor = null,
        ILibraryActivityNotifier? notifier = null,
        IUiDispatcher? dispatcher = null,
        IPageRefreshLoop? pageRefresh = null,
        IMediaPreviewResolver? preview = null,
        IExplicitComicFolderImportService? comicFolderImport = null,
        IFolderPicker? folderPicker = null,
        IUiWriteGate? uiWrites = null,
        IThumbnailPresentationLoader? thumbnailLoader = null,
        LibraryFilterViewModel? filter = null,
        ILibraryLifecycleService? lifecycle = null,
        AudioPlayerViewModel? audioPlayer = null,
        ILibraryLifecycleActionDialogService? lifecycleDialog = null,
        Func<CancellationToken, Task>? comicReaderReset = null,
        IStartupCoordinator? startupCoordinator = null)
    {
        preview ??= new FixedPreviewResolver();
        return new LibraryViewModel(
            library,
            missingRecords ?? new RecordingMissingRecordService(),
            sortPreferences ?? new RecordingSortPreferenceService(
                LibrarySortPreference.Default),
            new LibrarySelectionViewModel(),
            CreateMissingRecordsViewModel(),
            filter ?? new LibraryFilterViewModel(
                new EmptyTaxonomySearchService(),
                UiStringTestData.Library()),
            new LibraryInspectorViewModel(
                CreateEditor(metadataService ?? new RecordingMetadataGateway()),
                preview,
                comicReader: null,
                resetComicReader: comicReaderReset),
            reveal ?? new FakeRevealService(),
            preview,
            dialog ?? new RecordingLibraryBatchEditDialogService(false),
            missingDialog ?? new RecordingMissingRecordDialogService(false),
            batchEditor ?? new RecordingLibraryBatchEditorService(
                LibraryBatchUndoState.Unavailable),
            notifier ?? new LibraryActivityNotifier(),
            dispatcher ?? new ImmediateDispatcher(),
            UiStringTestData.Library(),
            comicFolderImport ?? new RecordingComicFolderImportService(),
            folderPicker ?? new RecordingFolderPicker(),
            thumbnailLoader ?? new PreviewOnlyThumbnailLoader(preview),
            new MediaOperationCoordinator(),
            pageRefresh: pageRefresh,
            uiWrites: uiWrites,
            audioPlayer: audioPlayer,
            lifecycle: lifecycle,
            lifecycleDialog: lifecycleDialog ??
                new RecordingLibraryLifecycleActionDialogService(),
            startupCoordinator: startupCoordinator);
    }

    private static RecordingLibraryQueryService AudioLibrary(
        Guid firstId,
        Guid secondId)
    {
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        library.Result.Add(new LibraryAssetDto(
            firstId,
            "first.wav",
            "First audio",
            MediaKind.Audio,
            DateTimeOffset.Parse("2026-12-03T10:00:00Z"),
            MetadataVersion: 3,
            LifecycleVersion: 1,
            LifecycleState: LibraryLifecycleState.Active));
        library.Result.Add(new LibraryAssetDto(
            secondId,
            "second.wav",
            "Second audio",
            MediaKind.Audio,
            DateTimeOffset.Parse("2026-12-03T10:01:00Z"),
            MetadataVersion: 3,
            LifecycleVersion: 1,
            LifecycleState: LibraryLifecycleState.Active));
        return library;
    }

    private static RecordingLibraryQueryService EbookLibrary(
        params (Guid Id, string Name, int Minute)[] items)
    {
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        foreach ((Guid id, string name, int minute) in items)
        {
            library.Result.Add(new LibraryAssetDto(
                id,
                name.ToLowerInvariant() + ".pdf",
                name,
                MediaKind.EBook,
                DateTimeOffset.Parse("2026-12-03T09:00:00Z")
                    .AddMinutes(minute),
                MetadataVersion: 3,
                LifecycleVersion: 1,
                LifecycleState: LibraryLifecycleState.Active));
        }
        return library;
    }

    private static (
        LibraryViewModel ViewModel,
        AudioPlaybackSession Session,
        GatedAudioSessionProvider Provider,
        RecordingLibraryQueryService Library,
        Guid FirstId,
        Guid SecondId,
        Guid ThirdId,
        LibraryActivityNotifier Notifier) CreateBatchAudioFixture(string suffix)
    {
        Guid firstId = Guid.NewGuid();
        Guid secondId = Guid.NewGuid();
        Guid thirdId = Guid.NewGuid();
        RecordingLibraryQueryService library = AudioLibrary(
            firstId,
            secondId);
        library.Result.Add(new LibraryAssetDto(
            thirdId,
            "third.wav",
            "Third audio",
            MediaKind.Audio,
            DateTimeOffset.Parse("2026-12-03T10:02:00Z"),
            MetadataVersion: 4,
            LifecycleVersion: 1,
            LifecycleState: LibraryLifecycleState.Active));
        AudioSpaceBinding binding = new(
            WriterSessionReference.ForLegacy(
                new LegacyOwnerInstanceId(Guid.NewGuid()),
                Guid.NewGuid(),
                Guid.NewGuid()),
            new RootIdentity(
                1,
                "00000000000000000000000000000001"),
            Path.Combine(
                AppContext.BaseDirectory,
                $"batch-{suffix}.db"),
            Path.Combine(
                AppContext.BaseDirectory,
                $"batch-{suffix}-library"));
        var session = new AudioPlaybackSession(
            new NeverOpenedAudioAccess(binding),
            new NeverPlayedAudioAdapter());
        var provider = new GatedAudioSessionProvider(session);
        var notifier = new LibraryActivityNotifier();
        var audio = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            provider,
            libraryActivityNotifier: notifier);
        return (
            CreateViewModel(
                library,
                notifier: notifier,
                audioPlayer: audio),
            session,
            provider,
            library,
            firstId,
            secondId,
            thirdId,
            notifier);
    }

    private static async Task<BatchPlayNextFixture>
        CreateBatchPlayNextFixtureAsync(
            string suffix,
            CancellationToken cancellationToken,
            bool includeQueue = true,
            bool duplicateB = false,
            bool conflictC = false,
            int fillerCount = 0,
            AudioRepeatMode repeatMode = AudioRepeatMode.Off,
            bool shuffle = false,
            bool blockingStore = false)
    {
        Guid aId = Guid.Parse("8a000000-0000-4000-8000-000000000001");
        Guid bId = Guid.Parse("8a000000-0000-4000-8000-000000000002");
        Guid cId = Guid.Parse("8a000000-0000-4000-8000-000000000003");
        Guid dId = Guid.Parse("8a000000-0000-4000-8000-000000000004");
        Guid aEntryId =
            Guid.Parse("8b000000-0000-4000-8000-000000000001");
        Guid bEntryId =
            Guid.Parse("8b000000-0000-4000-8000-000000000002");
        Guid dEntryId =
            Guid.Parse("8b000000-0000-4000-8000-000000000004");
        var library = new RecordingLibraryQueryService();
        library.Result.Clear();
        foreach ((Guid id, string file, string display, int minute) in new[]
        {
            (cId, "c.wav", "C audio", 0),
            (bId, "b.wav", "B audio", 1),
            (aId, "a.wav", "A audio", 2),
            (dId, "d.wav", "D audio", 3)
        })
        {
            library.Result.Add(new LibraryAssetDto(
                id,
                file,
                display,
                MediaKind.Audio,
                DateTimeOffset.Parse("2026-12-19T10:00:00Z")
                    .AddMinutes(minute),
                MetadataVersion: 3,
                LifecycleVersion: 1,
                LifecycleState: LibraryLifecycleState.Active));
        }

        AudioSpaceBinding binding = new(
            WriterSessionReference.ForLegacy(
                new LegacyOwnerInstanceId(Guid.NewGuid()),
                Guid.NewGuid(),
                Guid.NewGuid()),
            new RootIdentity(
                1,
                "00000000000000000000000000000001"),
            Path.Combine(
                AppContext.BaseDirectory,
                $"play-next-{suffix}.db"),
            Path.Combine(
                AppContext.BaseDirectory,
                $"play-next-{suffix}-library"));
        var aEntry = new AudioQueueEntry(
            aEntryId,
            new AudioAssetReference(aId, 3));
        var bEntry = new AudioQueueEntry(
            bEntryId,
            new AudioAssetReference(bId, 3));
        var dEntry = new AudioQueueEntry(
            dEntryId,
            new AudioAssetReference(dId, 3));
        var entries = new List<AudioQueueEntry>();
        if (includeQueue)
        {
            if (conflictC)
            {
                entries.Add(new AudioQueueEntry(
                    cId,
                    new AudioAssetReference(bId, 3)));
            }
            else if (duplicateB)
            {
                entries.Add(bEntry);
                entries.Add(new AudioQueueEntry(
                    Guid.Parse(
                        "8b000000-0000-4000-8000-000000000005"),
                    new AudioAssetReference(bId, 3)));
            }
            else
            {
                entries.Add(bEntry);
            }
            entries.Add(aEntry);
            entries.Add(dEntry);
            for (int index = 1; index <= fillerCount; index++)
            {
                Guid fillerAssetId = Guid.Parse(
                    "8c000000-0000-4000-8000-"
                    + index.ToString(
                        "D12",
                        System.Globalization.CultureInfo.InvariantCulture));
                Guid fillerEntryId = Guid.Parse(
                    "8d000000-0000-4000-8000-"
                    + index.ToString(
                        "D12",
                        System.Globalization.CultureInfo.InvariantCulture));
                entries.Add(new AudioQueueEntry(
                    fillerEntryId,
                    new AudioAssetReference(fillerAssetId, 3)));
            }
        }

        var progress =
            new Dictionary<Guid, AudioSavedProgress>();
        if (includeQueue)
        {
            progress[aEntryId] = new AudioSavedProgress(
                new AudioSourceVersion(
                    aId,
                    3,
                    new string('a', 64),
                    1024),
                TimeSpan.FromMilliseconds(12250),
                TimeSpan.FromSeconds(60),
                Completed: false);
        }
        Guid? currentEntryId = includeQueue ? aEntryId : null;
        Guid[] playbackOrder = entries
            .Select(entry => entry.EntryId)
            .ToArray();
        var persistentSnapshot = new AudioPersistentSnapshot(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            entries,
            currentEntryId,
            progress,
            repeatMode,
            shuffle,
            playbackOrder);
        var queueSnapshot = new AudioQueueSnapshot(
            binding,
            entries,
            currentEntryId,
            progress,
            repeatMode,
            shuffle,
            playbackOrder);
        BlockingAudioQueueProgressStore? store = blockingStore
            ? new BlockingAudioQueueProgressStore(binding, persistentSnapshot)
            : null;
        var session = new AudioPlaybackSession(
            new NeverOpenedAudioAccess(binding),
            new NeverPlayedAudioAdapter(),
            store);
        if (store is null)
        {
            await session.RestoreAsync(queueSnapshot, cancellationToken);
        }

        var notifier = new LibraryActivityNotifier();
        var audio = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new FixedAudioSessionProvider(session),
            libraryActivityNotifier: notifier);
        await audio.InitializeAsync(cancellationToken);
        LibraryViewModel viewModel = CreateViewModel(
            library,
            notifier: notifier,
            audioPlayer: audio);
        await viewModel.LoadAsync(cancellationToken);
        return new BatchPlayNextFixture(
            viewModel,
            audio,
            session,
            library,
            aId,
            bId,
            cId,
            dId,
            aEntryId,
            bEntryId,
            dEntryId,
            queueSnapshot,
            store);
    }

    private static void AssertQueueUnchanged(
        AudioQueueSnapshot expected,
        AudioQueueSnapshot actual)
    {
        Assert.Equal(expected.CurrentEntryId, actual.CurrentEntryId);
        Assert.Equal(expected.RepeatMode, actual.RepeatMode);
        Assert.Equal(expected.Shuffle, actual.Shuffle);
        Assert.Equal(
            expected.Entries.Select(entry => entry.EntryId),
            actual.Entries.Select(entry => entry.EntryId));
        Assert.Equal(
            expected.Entries.Select(entry => entry.Asset),
            actual.Entries.Select(entry => entry.Asset));
        Assert.Equal(expected.PlaybackOrder, actual.PlaybackOrder);
        Assert.Equal(expected.Progress.Count, actual.Progress.Count);
        foreach (KeyValuePair<Guid, AudioSavedProgress> pair in expected.Progress)
        {
            Assert.Equal(pair.Value, actual.Progress[pair.Key]);
        }
    }

    private sealed record BatchPlayNextFixture(
        LibraryViewModel ViewModel,
        AudioPlayerViewModel Audio,
        AudioPlaybackSession Session,
        RecordingLibraryQueryService Library,
        Guid AId,
        Guid BId,
        Guid CId,
        Guid DId,
        Guid AEntryId,
        Guid BEntryId,
        Guid DEntryId,
        AudioQueueSnapshot Snapshot,
        BlockingAudioQueueProgressStore? Store);

    private static SearchNavigationAdapter LibraryNavigationAdapter(
        LibraryViewModel library,
        ShellViewModel shell)
    {
        var target = new SearchTargetSelection(
            library.OpenSearchTargetSelectionAsync,
            (_, _) => Task.FromResult(false),
            (_, _, _) => Task.FromResult(false),
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            (_, _, _) => Task.CompletedTask,
            isLibrarySelectionCurrent:
                library.IsProgrammaticSelectionRequestCurrent,
            publishLibrarySelectionPresentation:
                library.PublishProgrammaticSelection,
            revertLibrarySelectionPresentation:
                library.TryRevertProgrammaticSelection);
        return new SearchNavigationAdapter(
            new MetadataEditorRegistry(),
            new UiWriteGate(new MediaOperationCoordinator()),
            shell,
            target);
    }

    private static async Task<(
        LibraryViewModel ViewModel,
        RecordingLibraryQueryService Library,
        LibraryAssetDto Asset)> CreateRestrictiveEmptyResultsAsync(
            CancellationToken cancellationToken,
            Action<LibraryViewModel>? observeBeforeEmpty = null)
    {
        var library = new RecordingLibraryQueryService();
        LibraryAssetDto asset = library.Result[0];
        library.Result.Clear();
        library.Result.Add(asset);
        var startup = new FakeStartupCoordinator();
        startup.Publish(new StartupStatus(
            StartupState.Ready,
            "Library ready.",
            []));
        LibraryViewModel viewModel = CreateViewModel(
            library,
            startupCoordinator: startup);
        await viewModel.LoadAsync(cancellationToken);
        await viewModel.ChangeSortAsync(
            LibrarySortField.ActualFilename,
            LibrarySortDirection.Descending,
            cancellationToken);
        observeBeforeEmpty?.Invoke(viewModel);
        library.Result.Clear();
        LibraryQuery restricted = LibraryQuery.Create(
            "missing-search",
            LibraryMediaFilter.Image,
            [],
            null,
            [],
            false,
            false,
            true,
            LibraryDisplayNameFilter.All,
            LibrarySortField.ActualFilename,
            LibrarySortDirection.Descending);
        Assert.True(await viewModel.TryApplyFilterCandidateAsync(
            restricted,
            cancellationToken));
        Assert.Empty(viewModel.Items);
        return (viewModel, library, asset);
    }

    private static MetadataEditorViewModel CreateEditor(
        IMetadataEditorService service) =>
        new(
            service,
            new BlockingDebounceScheduler(),
            UiStringTestData.MetadataEditor());

    private static LibraryMissingRecordsViewModel CreateMissingRecordsViewModel() =>
        new(new InMemoryUiStringProvider(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [UiTextKey.LibraryMissingRecordsCount] = "Missing files ({0})",
                [UiTextKey.LibraryMissingRecordAccessibleName] =
                    "Missing library file {0}; actual file {1}"
            }));

    private sealed class RecordingMissingRecordService : ILibraryMissingRecordService
    {
        public LibraryMissingRecordListDto Result { get; set; } = new(
            "C:\\library",
            1,
            [
                new LibraryMissingRecordDto(
                    Guid.Parse("33333333-3333-3333-3333-333333333333"),
                    "missing.jpg",
                    "缺失素材",
                    "missing.jpg",
                    1,
                    DateTimeOffset.Parse("2026-08-24T10:00:00Z"),
                    ExpectedLifecycleVersion: 1)
            ]);

        public LibraryRemoveMissingRequest? RemovedRequest { get; private set; }

        public LibraryRemoveMissingResult RemoveResult { get; set; } =
            new(true, null);

        public int SearchCallCount { get; private set; }

        public int GetDetailsCallCount { get; private set; }

        public Task<LibraryMissingRecordListDto> SearchAsync(
            LibraryMissingRecordQuery query,
            CancellationToken cancellationToken)
        {
            _ = query;
            _ = cancellationToken;
            SearchCallCount++;
            return Task.FromResult(Result);
        }

        public Task<LibraryRemoveMissingResult> RemoveAsync(
            LibraryRemoveMissingRequest request,
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            RemovedRequest = request;
            if (!RemoveResult.Succeeded)
            {
                return Task.FromResult(RemoveResult);
            }

            Result = Result with
            {
                TotalCount = 0,
                Items = []
            };
            return Task.FromResult(new LibraryRemoveMissingResult(true, null));
        }
    }

    private sealed class RecordingMissingRecordDialogService(bool confirmed)
        : ILibraryMissingRecordDialogService
    {
        public bool Confirmed { get; set; } = confirmed;

        public TaskCompletionSource? ConfirmationStarted { get; init; }

        public TaskCompletionSource<bool>? ConfirmationCompletion
        {
            get;
            init;
        }

        public async Task<bool> ConfirmRemovalAsync(
            LibraryMissingRecordDto record,
            CancellationToken cancellationToken)
        {
            _ = record;
            ConfirmationStarted?.TrySetResult();
            if (ConfirmationCompletion is not null)
            {
                return await ConfirmationCompletion.Task.WaitAsync(
                    cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return Confirmed;
        }

        public Task<bool> ConfirmReassociationAsync(
            LibraryMissingReassociationProposal proposal,
            CancellationToken cancellationToken)
        {
            _ = proposal;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Confirmed);
        }
    }

    private sealed class RecordingLibraryLifecycleActionDialogService(
        bool confirmed = true) : ILibraryLifecycleActionDialogService
    {
        public bool Confirmed { get; set; } = confirmed;

        public int ConfirmCallCount { get; private set; }

        public LibraryLifecyclePreview? ShownPreview { get; private set; }

        public LibraryLifecycleAction? LastAction => ShownPreview?.Request.Action;

        public Action? OnConfirm { get; init; }

        public Task<bool> ConfirmAsync(
            LibraryLifecyclePreview preview,
            string displayName,
            string actualFilename,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ConfirmCallCount++;
            ShownPreview = preview;
            OnConfirm?.Invoke();
            _ = displayName;
            _ = actualFilename;
            return Task.FromResult(Confirmed);
        }
    }

    private sealed class RecordingComicReaderReset
    {
        public int CallCount { get; private set; }

        public Task ResetAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLibraryLifecycleService
        : ILibraryLifecycleService
    {
        public LibraryLifecycleHostScope Scope { get; } = new(
            SpaceIdentityState.Assigned,
            new SpaceId(
                Guid.Parse("88888888-8888-8888-8888-888888888888")),
            Guid.Parse("99999999-9999-9999-9999-999999999999"));

        public int PreviewCallCount { get; private set; }

        public Guid? PreviewAssetOverride { get; init; }

        public LibraryLifecycleHostScope? PreviewScopeOverride { get; set; }

        public int CommitCallCount { get; private set; }

        public int ScopeCallCount { get; private set; }

        public LibraryLifecycleState CurrentState { get; set; } =
            LibraryLifecycleState.Archived;

        public bool ReaderUseHeld { get; set; }

        public Action? OnPreview { get; init; }

        public LibraryLifecycleRequest? LastRequest { get; private set; }

        public LibraryLifecyclePreview? LastPreview { get; private set; }

        public LibraryLifecycleResult? CommitResultOverride { get; init; }

        public IReadOnlyList<string> CommitIssueCodes { get; init; } = [];

        public Action? OnCommit { get; init; }

        public bool ThrowCommittedException { get; init; }

        public TaskCompletionSource? ScopeStarted { get; init; }

        public TaskCompletionSource<LibraryLifecycleHostScope>?
            ScopeCompletion { get; init; }

        public Task<LibraryLifecycleHostScope> GetScopeAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ScopeCallCount++;
            ScopeStarted?.TrySetResult();
            return ScopeCompletion?.Task
                ?? Task.FromResult(Scope);
        }

        public Task<LibraryLifecycleResult> PreviewAsync(
            LibraryLifecycleRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PreviewCallCount++;
            OnPreview?.Invoke();
            LastRequest = request;
            if (ReaderUseHeld)
            {
                return Task.FromResult(new LibraryLifecycleResult(
                    LibraryLifecycleStatus.Blocked,
                    null,
                    null,
                    [new LibraryLifecycleIssue(
                        LibraryLifecycleCode.ActiveWork)]));
            }
            var binding = new LibraryLifecycleBinding(
                PreviewScopeOverride ?? Scope,
                PreviewAssetOverride ?? request.AssetId,
                request.ExpectedMetadataVersion,
                request.ExpectedLifecycleVersion,
                new LibraryLifecycleContentIdentity(
                    MediaKind.Image,
                    LibraryAssetEntryKind.File,
                    new string('A', 64),
                    3),
                "archived.jpg");
            var preview = new LibraryLifecyclePreview(
                request,
                binding,
                CurrentState,
                TargetState(request.Action));
            LastPreview = preview;
            return Task.FromResult(new LibraryLifecycleResult(
                LibraryLifecycleStatus.Ready,
                preview,
                null,
                []));
        }

        public Task<LibraryLifecycleResult> CommitAsync(
            LibraryLifecyclePreview preview,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CommitCallCount++;
            Assert.Same(LastPreview, preview);
            var operation = new LibraryLifecycleRecordedOperation(
                preview,
                preview.Binding with
                {
                    LifecycleVersion =
                        preview.Binding.LifecycleVersion + 1
                });
            OnCommit?.Invoke();
            if (CommitResultOverride is not null)
            {
                return Task.FromResult(CommitResultOverride);
            }
            if (ThrowCommittedException)
            {
                return Task.FromException<LibraryLifecycleResult>(
                    new LibraryLifecycleServiceException(
                        LibraryLifecycleCode.StoreFailed,
                        LibraryLifecyclePhase.Commit,
                        preview.Request.OperationId,
                        LibraryLifecycleCommitKnowledge.Committed,
                        new IOException("simulated commit cleanup failure"),
                        operation,
                        [new IOException("simulated cleanup failure")]));
            }

            return Task.FromResult(new LibraryLifecycleResult(
                LibraryLifecycleStatus.Committed,
                null,
                operation,
                CommitIssueCodes
                    .Select(code => new LibraryLifecycleIssue(code))
                    .ToArray()));
        }

        private static LibraryLifecycleState TargetState(
            LibraryLifecycleAction action) =>
            action switch
            {
                LibraryLifecycleAction.Archive =>
                    LibraryLifecycleState.Archived,
                LibraryLifecycleAction.Remove =>
                    LibraryLifecycleState.Removed,
                LibraryLifecycleAction.Restore =>
                    LibraryLifecycleState.Active,
                _ => throw new ArgumentOutOfRangeException(nameof(action))
            };

        public Task<LibraryLifecycleResult> GetOperationAsync(
            LibraryLifecycleHostScope expectedScope,
            Guid operationId,
            CancellationToken cancellationToken)
        {
            _ = expectedScope;
            _ = operationId;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new LibraryLifecycleResult(
                LibraryLifecycleStatus.NotFound,
                null,
                null,
                [new LibraryLifecycleIssue(LibraryLifecycleCode.NotFound)]));
        }
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Enqueue(Action callback) => callback();
    }

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        CancellationToken cancellationToken)
    {
        while (!condition())
        {
            await Task.Delay(10, cancellationToken);
        }
    }

    private sealed class DelayedTwoSearchLibraryService : ILibraryQueryService
    {
        private readonly TaskCompletionSource<bool> _firstSearchStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _releaseFirstSearch =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _callCount;

        public LibraryAssetDto FirstCard { get; } = new(
            Guid.Parse("55555555-5555-5555-5555-555555555555"),
            "stale.jpg",
            "旧查询结果",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
            Availability: LibraryAssetAvailability.Available);

        public LibraryAssetDto SecondCard { get; } = new(
            Guid.Parse("66666666-6666-6666-6666-666666666666"),
            "current.jpg",
            "当前查询结果",
            MediaKind.Image,
            DateTimeOffset.Parse("2026-08-23T10:00:00Z"),
            Availability: LibraryAssetAvailability.Available);

        public Task WaitForFirstSearchAsync(CancellationToken cancellationToken) =>
            _firstSearchStarted.Task.WaitAsync(cancellationToken);

        public void ReleaseFirstSearch() => _releaseFirstSearch.TrySetResult(true);

        public async Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken)
        {
            _ = query;
            int call = Interlocked.Increment(ref _callCount);
            if (call == 1)
            {
                _firstSearchStarted.TrySetResult(true);
                await _releaseFirstSearch.Task.WaitAsync(cancellationToken);
                return [FirstCard];
            }

            return [SecondCard];
        }

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken) =>
            Task.FromResult<LibraryAssetDetailsDto?>(null);
    }

    private sealed class RemovalRefreshBlockingLibraryService : ILibraryQueryService
    {
        private readonly TaskCompletionSource<bool> _refreshStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _searchCallCount;

        public Task WaitForRefreshAsync(CancellationToken cancellationToken) =>
            _refreshStarted.Task.WaitAsync(cancellationToken);

        public async Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken)
        {
            _ = query;
            int call = Interlocked.Increment(ref _searchCallCount);
            if (call == 1)
            {
                return [];
            }

            _refreshStarted.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return [];
        }

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken) =>
            Task.FromResult<LibraryAssetDetailsDto?>(null);
    }

    private sealed class RemovalRefreshFailingLibraryService : ILibraryQueryService
    {
        private int _searchCallCount;

        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken)
        {
            _ = query;
            _ = cancellationToken;
            int call = Interlocked.Increment(ref _searchCallCount);
            return call == 1
                ? Task.FromResult<IReadOnlyList<LibraryAssetDto>>([])
                : Task.FromException<IReadOnlyList<LibraryAssetDto>>(
                    new IOException("forced refresh failure"));
        }

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken) =>
            Task.FromResult<LibraryAssetDetailsDto?>(null);
    }

    private sealed class RecordingLibraryQueryService : ILibraryQueryService
    {
        public List<LibraryAssetDto> Result { get; } =
        [
            new LibraryAssetDto(
                Guid.Parse("11111111-1111-1111-1111-111111111111"),
                "photo.jpg",
                "杭州夜景",
                MediaKind.Image,
                DateTimeOffset.Parse("2026-08-22T10:00:00Z"),
                3),
            new LibraryAssetDto(
                Guid.Parse("22222222-2222-2222-2222-222222222222"),
                "video.mp4",
                "杭州延时",
                MediaKind.Video,
                DateTimeOffset.Parse("2026-08-23T10:00:00Z"),
                4)
        ];

        public LibraryQuery? LastQuery { get; private set; }

        public int SearchCallCount { get; private set; }

        public int GetDetailsCallCount { get; private set; }

        public int MetadataOnlyCallCount { get; private set; }

        public Dictionary<Guid, AudioTechnicalMetadata> AudioMetadataByAssetId
        {
            get;
        } = [];

        public List<LibraryAudioAlbumQuery> AlbumQueries
        {
            get;
        } = [];

        public List<LibraryAssetDto> AlbumTracks { get; } = [];

        public Exception? SearchException { get; set; }

        public Func<
            LibraryQuery,
            CancellationToken,
            Task<IReadOnlyList<LibraryAssetDto>>>? SearchHandler
        {
            get;
            set;
        }

        private TaskCompletionSource _detailsBlockedStarted =
            CreateSignal();
        private TaskCompletionSource<LibraryAssetDetailsDto?>? _blockedDetails;
        private LibraryAssetDetailsDto? _blockedDetailsValue;
        private Guid? _blockedDetailsAssetId;
        private bool _blockNextDetails;

        public Task BlockedDetailsStarted => _detailsBlockedStarted.Task;

        public void BlockNextDetails(Guid? assetId = null)
        {
            _blockNextDetails = true;
            _blockedDetailsAssetId = assetId;
            _detailsBlockedStarted = CreateSignal();
            _blockedDetails = new TaskCompletionSource<LibraryAssetDetailsDto?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void ReleaseBlockedDetails(bool returnNull = false) =>
            _blockedDetails?.TrySetResult(
                returnNull ? null : _blockedDetailsValue);

        public async Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken)
        {
            SearchCallCount++;
            LastQuery = query;
            if (SearchException is not null)
            {
                throw SearchException;
            }
            if (SearchHandler is not null)
            {
                return await SearchHandler(query, cancellationToken);
            }
            return Result.ToArray();
        }

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            GetDetailsCallCount++;
            LibraryAssetDto card = Result.Single(item => item.Id == assetId);
            var owner = new MetadataOwner(MetadataOwnerKind.MediaAsset, assetId);
            var details = new LibraryAssetDetailsDto(
                card,
                new MetadataDocument(owner, card.DisplayName, [], null, [], 0),
                3,
                new string('A', 64),
                AudioMetadataByAssetId.GetValueOrDefault(assetId));
            if (_blockNextDetails
                && (_blockedDetailsAssetId is null
                    || _blockedDetailsAssetId == assetId))
            {
                _blockNextDetails = false;
                _blockedDetailsAssetId = null;
                _blockedDetailsValue = details;
                _detailsBlockedStarted.TrySetResult();
                return _blockedDetails!.Task;
            }

            return Task.FromResult<LibraryAssetDetailsDto?>(details);
        }

        public Task<IReadOnlyList<LibraryAssetDto>>
            GetAudioAlbumTracksAsync(
                LibraryAudioAlbumQuery query,
                CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AlbumQueries.Add(query);
            return Task.FromResult<
                IReadOnlyList<LibraryAssetDto>>(
                AlbumTracks.ToArray());
        }

        public Task<LibraryMetadataOnlyDetailsDto?> GetMetadataOnlyDetailsAsync(
            LibraryMetadataOnlyDetailsRequest request,
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            MetadataOnlyCallCount++;
            LibraryAssetDto card = Result.Single(item => item.Id == request.AssetId);
            var owner = new MetadataOwner(
                MetadataOwnerKind.MediaAsset,
                request.AssetId);
            return Task.FromResult<LibraryMetadataOnlyDetailsDto?>(
                new LibraryMetadataOnlyDetailsDto(
                    request.AssetId,
                    card.ActualFilename,
                    card.DisplayName,
                    card.MediaKind,
                    card.CreatedAtUtc,
                    card.MetadataVersion,
                    request.ExpectedLifecycleState,
                    request.ExpectedLifecycleVersion,
                    new MetadataDocument(
                        owner,
                        card.DisplayName,
                        [],
                        null,
                        [],
                        card.MetadataVersion),
                    3,
                    new string('A', 64)));
        }

        private static TaskCompletionSource CreateSignal() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class RecordingGridSelection(
        params LibraryCardViewModel[] selectedItems)
        : ILibraryGridSelectionSurface
    {
        private readonly List<LibraryCardViewModel> _selected =
            [.. selectedItems];

        public int SelectedCount => _selected.Count;

        public LibraryCardViewModel? SingleSelectedItem =>
            SelectedCount == 1 ? _selected[0] : null;

        public void SelectOnly(
            IReadOnlyList<LibraryCardViewModel> items)
        {
            _selected.Clear();
            _selected.AddRange(items);
        }
    }

    private static EBookReaderBookmarkSearchHit BookmarkHit(
        Guid assetId,
        string bookTitle,
        Guid bookmarkId,
        string label) =>
        new(
            assetId,
            bookTitle,
            EBookFormat.Pdf,
            SourceLength: 1024,
            SourceSha256: new string('A', 64),
            Bookmark: new EBookReaderBookmark(
                bookmarkId,
                PositionIndex0: 0,
                PositionCount: 8,
                Label: label,
                CreatedAtUtc: DateTimeOffset.Parse(
                    "2026-12-03T08:00:00Z")),
            BookTitleMatch: false,
            BookmarkLabelMatch: true);

    private sealed class FixedBookmarkSearch(
        EBookReaderBookmarkSearchHit hit)
        : IEBookReaderBookmarkSearch
    {
        private readonly EBookReaderBookmarkSearchHit _hit = hit;

        public Task<EBookReaderBookmarkSearchResult> SearchAsync(
            string query,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new EBookReaderBookmarkSearchResult(
                [_hit],
                Limited: false,
                HasAvailableBookmarks: true));
        }

        public Task<EBookReaderBookmarkSearchPage> SearchPageAsync(
            EBookReaderBookmarkSearchPageRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new EBookReaderBookmarkSearchPage(
                [_hit],
                HasPrevious: false,
                HasNext: false,
                HasAvailableBookmarks: true));
        }

        public Task<EBookReaderBookmarkSearchHit?> FindExactAsync(
            Guid assetId,
            Guid bookmarkId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<EBookReaderBookmarkSearchHit?>(
                _hit.AssetId == assetId
                && _hit.Bookmark.Id == bookmarkId
                    ? _hit
                    : null);
        }
    }

    private sealed class UnavailableBookmarkSelectionPreview
        : IEBookReaderBookmarkSelectionPreviewService
    {
        public Task<EBookReaderBookmarkSelectionPreview>
            ReadSelectionPreviewAsync(
            EBookReaderBookmarkSearchHit expected,
            CancellationToken cancellationToken)
        {
            _ = expected;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromException<EBookReaderBookmarkSelectionPreview>(
                new NotSupportedException(
                    "Selection preview is not used by this fixture."));
        }
    }

    private sealed class PinnedGridSelection(
        LibraryCardViewModel selectedItem)
        : ILibraryGridSelectionSurface
    {
        public int SelectedCount => 1;

        public LibraryCardViewModel? SingleSelectedItem => selectedItem;

        public void SelectOnly(
            IReadOnlyList<LibraryCardViewModel> items)
        {
            _ = items;
        }
    }

    private static AudioTechnicalMetadata AudioTechnicalMetadata(
        string? albumArtist = null,
        string? track = null,
        string? disc = null,
        string? year = null) =>
        new(
            Album: null,
            AlbumArtist: AudioTag(albumArtist),
            Artist: null,
            Track: AudioTag(track),
            Disc: AudioTag(disc),
            Year: AudioTag(year),
            Duration: TimeSpan.FromSeconds(2),
            Bitrate: 320_000,
            CodecName: "flac",
            SampleRate: 44_100,
            Channels: 2);

    private static AudioTagMetadata? AudioTag(string? value) =>
        value is null
            ? null
            : new(value, AudioMetadataOrigin.FfprobeStreamTags);

    private sealed class OwnerAwareLibraryMetadataGateway(
        RecordingLibraryQueryService library) : IMetadataEditorService
    {
        public List<MetadataDocument> LoadedDocuments { get; } = [];

        public int SaveCallCount { get; private set; }

        public Task<MetadataDocument?> LoadAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (owner.Kind != MetadataOwnerKind.MediaAsset)
            {
                throw new InvalidOperationException("Expected a formal media asset owner.");
            }

            LibraryAssetDto card = library.Result.Single(item => item.Id == owner.Id);
            var document = new MetadataDocument(
                owner,
                card.DisplayName,
                [],
                null,
                [],
                card.MetadataVersion);
            LoadedDocuments.Add(document);
            return Task.FromResult<MetadataDocument?>(document);
        }

        public Task<MetadataSaveResult> SaveAsync(
            MetadataOwner owner,
            MetadataUpdate update,
            CancellationToken cancellationToken)
        {
            SaveCallCount++;
            throw new InvalidOperationException("This read-only fixture must not save metadata.");
        }
    }

    private sealed class RecordingMetadataGateway : IMetadataEditorService
    {
        public MetadataOwner? LoadedOwner { get; private set; }

        public int LoadCallCount { get; private set; }

        public Task<MetadataDocument?> LoadAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            LoadCallCount++;
            LoadedOwner = owner;
            return Task.FromResult<MetadataDocument?>(new MetadataDocument(
                owner,
                "杭州夜景",
                [],
                null,
                [],
                0));
        }

        public Task<MetadataSaveResult> SaveAsync(
            MetadataOwner owner,
            MetadataUpdate update,
            CancellationToken cancellationToken) =>
            Task.FromResult(new MetadataSaveResult(
                true,
                update.ExpectedVersion + 1,
                null));
    }

    private sealed class FixedPreviewResolver : IMediaPreviewResolver
    {
        public Task<PreviewDescriptor> ResolveAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken) =>
            Task.FromResult(new PreviewDescriptor(
                MediaKind.Image,
                "C:\\library\\photo.jpg",
                true));
    }

    private sealed class CountingThumbnailPresentationLoader
        : IThumbnailPresentationLoader
    {
        public int CallCount { get; private set; }

        public Task<ImageSource?> LoadAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            _ = owner;
            _ = cancellationToken;
            CallCount++;
            return Task.FromResult<ImageSource?>(null);
        }
    }

    private sealed class CountingPreviewResolver : IMediaPreviewResolver
    {
        public int CallCount { get; private set; }

        public Task<PreviewDescriptor> ResolveAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            _ = owner;
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            return Task.FromResult(new PreviewDescriptor(
                MediaKind.Image,
                @"T:\fixture\preview.png",
                Exists: true));
        }
    }

    private sealed class PreviewOnlyThumbnailLoader(
        IMediaPreviewResolver preview) : IThumbnailPresentationLoader
    {
        public async Task<ImageSource?> LoadAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            await preview.ResolveAsync(owner, cancellationToken);
            return null;
        }
    }

    private sealed class BlockingPreviewResolver : IMediaPreviewResolver
    {
        private TaskCompletionSource _blockedPreviewStarted =
            CreateSignal();
        private TaskCompletionSource<PreviewDescriptor>? _blockedPreview;
        private Guid? _blockedOwnerId;
        private Guid _pendingBlockedOwnerId;

        public Task BlockedPreviewStarted => _blockedPreviewStarted.Task;

        public void BlockNext(Guid ownerId)
        {
            _blockedOwnerId = ownerId;
            _pendingBlockedOwnerId = ownerId;
            _blockedPreviewStarted = CreateSignal();
            _blockedPreview = new TaskCompletionSource<PreviewDescriptor>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void ReleaseBlockedPreview() =>
            _blockedPreview?.TrySetResult(
                PreviewDescriptorFor(_pendingBlockedOwnerId));

        public Task<PreviewDescriptor> ResolveAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            if (_blockedPreview is not null
                && owner.Id == _blockedOwnerId)
            {
                _blockedOwnerId = null;
                _blockedPreviewStarted.TrySetResult();
                return _blockedPreview.Task;
            }

            return Task.FromResult(PreviewDescriptorFor(owner.Id));
        }

        private static PreviewDescriptor PreviewDescriptorFor(Guid ownerId) =>
            new(
                MediaKind.Image,
                $"C:\\library\\{ownerId}.jpg",
                true);

        private static TaskCompletionSource CreateSignal() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class BlockingLibraryMetadataService : IMetadataEditorService
    {
        private TaskCompletionSource _blockedLoadStarted =
            CreateSignal();
        private TaskCompletionSource<MetadataDocument?>? _blockedLoad;
        private MetadataOwner? _blockedOwner;
        private bool _blockNextLoad;

        public Dictionary<Guid, string> Names { get; } = [];

        public Task BlockedLoadStarted => _blockedLoadStarted.Task;

        public void BlockNextLoad()
        {
            _blockNextLoad = true;
            _blockedLoadStarted = CreateSignal();
            _blockedLoad = new TaskCompletionSource<MetadataDocument?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void ReleaseBlockedLoad(string displayName)
        {
            MetadataOwner owner = _blockedOwner
                ?? throw new InvalidOperationException("No blocked load.");
            _blockedLoad?.TrySetResult(new MetadataDocument(
                owner,
                displayName,
                [],
                null,
                [],
                0));
        }

        public Task<MetadataDocument?> LoadAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            _ = cancellationToken;
            if (_blockNextLoad)
            {
                _blockNextLoad = false;
                _blockedOwner = owner;
                _blockedLoadStarted.TrySetResult();
                return _blockedLoad!.Task;
            }

            Names.TryGetValue(owner.Id, out string? displayName);
            return Task.FromResult<MetadataDocument?>(new MetadataDocument(
                owner,
                displayName,
                [],
                null,
                [],
                0));
        }

        public Task<MetadataSaveResult> SaveAsync(
            MetadataOwner owner,
            MetadataUpdate update,
            CancellationToken cancellationToken)
        {
            _ = owner;
            _ = cancellationToken;
            return Task.FromResult(new MetadataSaveResult(
                true,
                update.ExpectedVersion + 1,
                null));
        }

        private static TaskCompletionSource CreateSignal() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class FakeRevealService : IAssetRevealService
    {
        public Guid? RevealedId { get; private set; }

        public Task<AssetRevealResult> RevealAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            RevealedId = assetId;
            return Task.FromResult(new AssetRevealResult(true, null));
        }
    }

    private sealed class RecordingSortPreferenceService(
        LibrarySortPreference loaded) : ILibrarySortPreferenceService
    {
        public int LoadCount { get; private set; }

        public Task<LibrarySortPreference> LoadAsync(
            CancellationToken cancellationToken)
        {
            LoadCount++;
            return Task.FromResult(loaded);
        }

        public Task<string?> SaveAsync(
            LibrarySortPreference preference,
            CancellationToken cancellationToken) =>
            Task.FromResult<string?>(null);
    }

    private sealed class EmptyTaxonomySearchService : ITaxonomySearchService
    {
        public Task<IReadOnlyList<TaxonomyTermDto>> SearchAsync(
            TraceFold.Media.Domain.Metadata.TaxonomyKind kind,
            string? query,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TaxonomyTermDto>>([]);
    }

    private sealed class BlockingDebounceScheduler : IDebounceScheduler
    {
        public Task DelayAsync(
            TimeSpan delay,
            CancellationToken cancellationToken) =>
            Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }

    private sealed class RecordingLibraryBatchEditDialogService(
        bool applied,
        Action? onShow = null) : ILibraryBatchEditDialogService
    {
        public IReadOnlyList<LibrarySelectionEntry> Selection { get; private set; } = [];

        public Task<LibraryBatchEditDialogResult> ShowAsync(
            IReadOnlyList<LibrarySelectionEntry> selection,
            CancellationToken cancellationToken)
        {
            Selection = selection.ToArray();
            onShow?.Invoke();
            LibraryBatchApplyResult? result = applied
                ? new(true, selection.Count, 0, 0, true, null)
                : null;
            return Task.FromResult(new LibraryBatchEditDialogResult(
                applied,
                result));
        }
    }

    private sealed class RecordingLibraryBatchEditorService : ILibraryBatchEditorService
    {
        private LibraryBatchUndoState _undoState;
        private readonly LibraryBatchUndoResult _undoResult;
        private readonly Guid? _protectedAssetId;

        public RecordingLibraryBatchEditorService(
            LibraryBatchUndoState undoState,
            LibraryBatchUndoResult? undoResult = null,
            Guid? protectedAssetId = null)
        {
            _undoState = undoState;
            _undoResult = undoResult
                ?? new LibraryBatchUndoResult(false, 0, "library.batch.undo_unavailable");
            _protectedAssetId = protectedAssetId;
        }

        public LibraryBatchUndoState UndoState => _undoState;

        public List<Guid> InvalidatedAssetIds { get; } = [];

        public event EventHandler? UndoStateChanged;

        public void PublishUndoState(LibraryBatchUndoState state)
        {
            _undoState = state;
            UndoStateChanged?.Invoke(this, EventArgs.Empty);
        }

        public Task<LibraryBatchPrepareResult> PrepareAsync(
            IReadOnlyList<LibrarySelectionEntry> selection,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public LibraryBatchPreviewDto Preview(
            LibraryBatchEditorDto editor,
            LibraryBatchEditDraft draft) => throw new NotSupportedException();

        public Task<LibraryBatchApplyResult> ApplyAsync(
            IReadOnlyList<LibrarySelectionEntry> selection,
            LibraryBatchEditDraft draft,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<LibraryBatchUndoResult> UndoLastAsync(
            CancellationToken cancellationToken)
        {
            PublishUndoState(LibraryBatchUndoState.Unavailable);
            return Task.FromResult(_undoResult);
        }

        public void InvalidateUndoFor(Guid assetId)
        {
            InvalidatedAssetIds.Add(assetId);
            if (_protectedAssetId == assetId)
            {
                PublishUndoState(LibraryBatchUndoState.Unavailable);
            }
        }
    }

    private sealed class ManualPageRefreshLoop : IPageRefreshLoop
    {
        private Func<CancellationToken, Task>? _refresh;

        public int StartCount { get; private set; }

        public int StopCount { get; private set; }

        public bool IsActive => _refresh is not null;

        public void Start(Func<CancellationToken, Task> refreshAsync)
        {
            StartCount++;
            _refresh = refreshAsync;
        }

        public Task StopAsync()
        {
            StopCount++;
            _refresh = null;
            return Task.CompletedTask;
        }

        public Task InvokeAsync(CancellationToken cancellationToken) =>
            _refresh?.Invoke(cancellationToken) ?? Task.CompletedTask;
    }

    private sealed class RecordingComicFolderImportService
        : IExplicitComicFolderImportService
    {
        public InboxExclusiveWorkStatus CoordinationStatus { get; set; } =
            InboxExclusiveWorkStatus.Idle;

        public ExplicitComicFolderPreview? Preview { get; set; }
        public TaskCompletionSource? PreviewStarted { get; set; }
        public TaskCompletionSource<ExplicitComicFolderPreview>?
            PreviewCompletion { get; set; }
        public TaskCompletionSource? ImportStarted { get; set; }
        public TaskCompletionSource<ExplicitComicFolderImportResult>?
            ImportCompletion { get; set; }
        public ExplicitComicFolderImportResult Result { get; set; } = new(
            ExplicitComicFolderImportOutcome.Failed,
            "test.not_configured",
            null,
            null,
            string.Empty);
        public ExplicitComicFolderImportConfirmation? LastConfirmation
            { get; private set; }
        public int ImportCalls { get; private set; }

        public Task<ExplicitComicFolderPreview> PreviewFolderAsync(
            string sourceDirectory,
            IReadOnlyList<string>? importPageOrder,
            CancellationToken cancellationToken)
        {
            _ = sourceDirectory;
            _ = importPageOrder;
            cancellationToken.ThrowIfCancellationRequested();
            PreviewStarted?.TrySetResult();
            if (PreviewCompletion is not null)
            {
                return PreviewCompletion.Task;
            }
            return Task.FromResult(Preview
                ?? throw new InvalidOperationException("test.preview_missing"));
        }

        public async Task<ExplicitComicFolderImportResult> ImportPreviewAsync(
            ExplicitComicFolderPreview preview,
            ExplicitComicFolderImportConfirmation confirmation,
            CancellationToken cancellationToken)
        {
            _ = preview;
            ImportCalls++;
            cancellationToken.ThrowIfCancellationRequested();
            LastConfirmation = confirmation;
            ImportStarted?.TrySetResult();
            if (ImportCompletion is not null)
            {
                return await ImportCompletion.Task;
            }

            return Result;
        }
    }

    private sealed class RecordingFolderPicker : IFolderPicker
    {
        public RecordingFolderPicker(string? selectedSource = null) =>
            SelectedSource = selectedSource;

        public string? SelectedSource { get; set; }
        public TaskCompletionSource? PickStarted { get; set; }
        public TaskCompletionSource<string?>? PickCompletion { get; set; }

        public async Task<string?> PickFolderAsync(
            string title,
            CancellationToken cancellationToken)
        {
            _ = title;
            cancellationToken.ThrowIfCancellationRequested();
            PickStarted?.TrySetResult();
            if (PickCompletion is not null)
            {
                return await PickCompletion.Task;
            }

            return SelectedSource;
        }
    }

    private sealed class FixedAudioSessionProvider(
        AudioPlaybackSession session) : IAudioLibrarySessionProvider
    {
        public Task<AudioPlaybackSession> GetOrCreateAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(session);
        }
    }

    private sealed class GatedAudioSessionProvider(
        AudioPlaybackSession session) : IAudioLibrarySessionProvider
    {
        private readonly object _sync = new();
        private readonly TaskCompletionSource _release = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        public int GetCalls { get; private set; }

        public async Task<AudioPlaybackSession> GetOrCreateAsync(
            CancellationToken cancellationToken)
        {
            TaskCompletionSource release;
            lock (_sync)
            {
                GetCalls++;
                release = _release;
            }
            Started.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return session;
        }

        public void Release() => _release.TrySetResult();
    }

    private sealed class BlockingAudioQueueProgressStore(
        AudioSpaceBinding binding,
        AudioPersistentSnapshot snapshot) : IAudioQueueProgressStore
    {
        private readonly TaskCompletionSource _saveStarted = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseSave = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public AudioSpaceBinding Binding { get; } = binding;
        public Task SaveStarted => _saveStarted.Task;

        public void ReleaseSave() => _releaseSave.TrySetResult();

        public Task<AudioStoredSession?> LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<AudioStoredSession?>(
                new AudioStoredSession(1, snapshot));
        }

        public async Task<AudioStateSaveResult> SaveAsync(
            long expectedRevision,
            AudioPersistentSnapshot snapshot,
            CancellationToken cancellationToken)
        {
            _ = snapshot;
            _saveStarted.TrySetResult();
            await _releaseSave.Task.WaitAsync(cancellationToken);
            return new AudioStateSaveResult(
                AudioStateSaveStatus.Saved,
                expectedRevision + 1);
        }
    }

    private sealed class NeverOpenedAudioAccess(
        AudioSpaceBinding binding) : IAudioSourceAccess
    {
        public AudioSpaceBinding Binding { get; } = binding;

        public Task<IAudioSourceLease> OpenAsync(
            AudioAssetReference asset,
            CancellationToken cancellationToken)
        {
            _ = asset;
            _ = cancellationToken;
            throw new InvalidOperationException(
                "test.audio_source_must_not_open");
        }
    }

    private sealed class NeverPlayedAudioAdapter
        : IAudioPlaybackAdapter
    {
        public event Action<AudioPlaybackObservation>? PlaybackChanged
        {
            add { }
            remove { }
        }

        public Task<AudioPlaybackObservation> PrepareAsync(
            Guid playbackId,
            IAudioSourceLease source,
            TimeSpan? resumePosition,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "test.audio_adapter_must_not_run");

        public Task<AudioPlaybackObservation> PlayAsync(
            Guid playbackId,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "test.audio_adapter_must_not_run");

        public Task<AudioPlaybackObservation> PauseAsync(
            Guid playbackId,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "test.audio_adapter_must_not_run");

        public Task<AudioPlaybackObservation> SeekAsync(
            Guid playbackId,
            TimeSpan position,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "test.audio_adapter_must_not_run");

        public Task StopAsync(CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
