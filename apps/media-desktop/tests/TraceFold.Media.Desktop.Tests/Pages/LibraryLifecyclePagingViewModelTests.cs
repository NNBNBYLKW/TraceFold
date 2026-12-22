using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.UI.Xaml;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Preview;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Application.Software.Import;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Dialogs;
using TraceFold.Media.Desktop.Pages;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Domain.Metadata;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Pages;

public sealed class LibraryLifecyclePagingViewModelTests
{
    [Fact]
    public async Task RealSqlite_archived_first_page_loads_more_and_keeps_selected_identity()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(connection)
            .Options;
        var factory = new Factory(options);
        await using (MediaDesktopDbContext context =
            await ((IDbContextFactory<MediaDesktopDbContext>)factory)
                .CreateDbContextAsync(
                TestContext.Current.CancellationToken))
        {
            await context.Database.EnsureCreatedAsync(
                TestContext.Current.CancellationToken);
            for (int index = 0; index < 65; index++)
            {
                context.MediaAssets.Add(ArchivedRow(
                    Guid.Parse(
                        $"00000000-0000-0000-0000-{index + 1:D12}"),
                    $"archived-{index:D3}.png",
                    index));
            }
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        var store = new EfLibraryQueryStore(factory);
        var settings = new FixedSettingsStore();
        var probe = new FixedAvailabilityProbe();
        var library = new LibraryQueryService(store, settings, probe);
        var paged = new LibraryPagedQueryService(store, settings, probe);
        LibraryFilterViewModel filter = ArchivedFilter();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            paged,
            filter);

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(64, viewModel.Items.Count);
        Assert.True(viewModel.HasMoreLifecycleItems);
        Assert.Equal(
            Visibility.Visible,
            viewModel.LifecycleLoadMoreVisibility);
        Guid selectedId = viewModel.Items[0].Id;
        viewModel.Selection.ReplaceFromGrid(
            [viewModel.Items[0]],
            viewModel.Items);

        await viewModel.LoadMoreLifecyclePageCommand.ExecuteAsync(null);

        Assert.Equal(65, viewModel.Items.Count);
        Assert.Equal(
            [selectedId],
            viewModel.Selection.SelectedIds);
        Assert.False(viewModel.HasMoreLifecycleItems);
        Assert.Equal(
            Visibility.Collapsed,
            viewModel.LifecycleLoadMoreVisibility);
        Assert.Equal(
            LibraryLifecycleState.Archived,
            viewModel.Filter.AppliedQuery.LifecycleState);

        Guid secondPageSelectedId = viewModel.Items[64].Id;
        viewModel.Selection.ReplaceFromGrid(
            [viewModel.Items[64]],
            viewModel.Items);
        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(65, viewModel.Items.Count);
        Assert.Equal(
            [secondPageSelectedId],
            viewModel.Selection.SelectedIds);
        Assert.Contains(
            viewModel.Items,
            item => item.Id == secondPageSelectedId);
    }

    [Fact]
    public async Task RealSqlite_active_default_pages_one_audio_then_second_page_and_keeps_selection()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(connection)
            .Options;
        var factory = new Factory(options);
        Guid firstAudioId = Guid.Parse(
            "00000000-0000-0000-0000-000000000001");
        Guid secondAudioId = Guid.Parse(
            "00000000-0000-0000-0000-000000000065");
        await using (MediaDesktopDbContext context =
            await ((IDbContextFactory<MediaDesktopDbContext>)factory)
                .CreateDbContextAsync(
                    TestContext.Current.CancellationToken))
        {
            await context.Database.EnsureCreatedAsync(
                TestContext.Current.CancellationToken);
            for (int index = 0; index < 65; index++)
            {
                MediaKind kind = index is 0 or 64
                    ? MediaKind.Audio
                    : MediaKind.Image;
                string extension = kind == MediaKind.Audio
                    ? "mp3"
                    : "png";
                DateTimeOffset created = index == 0
                    ? DateTimeOffset.UnixEpoch.AddMinutes(100)
                    : index == 64
                        ? DateTimeOffset.UnixEpoch.AddMinutes(10)
                        : DateTimeOffset.UnixEpoch
                            .AddMinutes(50)
                            .AddSeconds(index);
                context.MediaAssets.Add(ActiveMediaRow(
                    Guid.Parse(
                        $"00000000-0000-0000-0000-{index + 1:D12}"),
                    $"active-{index:D3}.{extension}",
                    kind,
                    index,
                    created));
            }
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        var store = new EfLibraryQueryStore(factory);
        var settings = new FixedSettingsStore();
        var probe = new FixedAvailabilityProbe();
        var library = new LibraryQueryService(store, settings, probe);
        var paged = new LibraryPagedQueryService(store, settings, probe);
        LibraryViewModel viewModel = CreateViewModel(library, paged);

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(64, viewModel.Items.Count);
        Assert.True(viewModel.HasMoreLifecycleItems);
        Assert.Single(
            viewModel.Items,
            item => item.Card.MediaKind == MediaKind.Audio);
        Assert.Equal(firstAudioId, viewModel.Items[0].Id);
        Assert.DoesNotContain(
            viewModel.Items,
            item => item.Id == secondAudioId);

        await viewModel.LoadMoreLifecyclePageCommand.ExecuteAsync(null);

        Assert.Equal(65, viewModel.Items.Count);
        Assert.Equal(
            2,
            viewModel.Items.Count(item =>
                item.Card.MediaKind == MediaKind.Audio));
        Assert.False(viewModel.HasMoreLifecycleItems);
        viewModel.Selection.ReplaceFromGrid(
            [viewModel.Items.Single(item => item.Id == secondAudioId)],
            viewModel.Items);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(65, viewModel.Items.Count);
        Assert.Equal(
            [secondAudioId],
            viewModel.Selection.SelectedIds);
        Assert.Contains(
            viewModel.Items,
            item => item.Id == secondAudioId);
    }

    [Fact]
    public async Task
        RealSqlite_pure_active_ebook_pages_excludes_missing_and_restores_manual_intent()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(connection)
            .Options;
        var factory = new Factory(options);
        string missingRelativePath = "ebook-010.epub";
        Guid missingId = Guid.Parse(
            "00000000-0000-0000-0000-000000000011");
        await using (MediaDesktopDbContext context =
            await ((IDbContextFactory<MediaDesktopDbContext>)factory)
                .CreateDbContextAsync(
                    TestContext.Current.CancellationToken))
        {
            await context.Database.EnsureCreatedAsync(
                TestContext.Current.CancellationToken);
            for (int index = 0; index < 66; index++)
            {
                context.MediaAssets.Add(ActiveMediaRow(
                    Guid.Parse(
                        $"00000000-0000-0000-0000-{index + 1:D12}"),
                    $"ebook-{index:D3}.epub",
                    MediaKind.EBook,
                    index,
                    DateTimeOffset.UnixEpoch.AddSeconds(index)));
            }
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        var store = new EfLibraryQueryStore(factory);
        var settings = new FixedSettingsStore(
            Path.GetFullPath(Path.GetTempPath()));
        var probe = new FixedAvailabilityProbe(
            new Dictionary<string, LibraryAssetAvailability>(
                StringComparer.Ordinal)
            {
                [missingRelativePath] =
                    LibraryAssetAvailability.ConfirmedMissing
            });
        var library = new LibraryQueryService(store, settings, probe);
        var paged = new LibraryPagedQueryService(store, settings, probe);
        LibraryFilterViewModel filter = ActiveFilter(
            LibraryMediaFilter.EBook);
        LibraryViewModel viewModel = CreateViewModel(
            library,
            paged,
            filter);

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(64, viewModel.Items.Count);
        Assert.True(viewModel.HasMoreLifecycleItems);
        Assert.DoesNotContain(
            viewModel.Items,
            item => item.Id == missingId);
        Assert.All(
            viewModel.Items,
            item => Assert.Equal(MediaKind.EBook, item.Card.MediaKind));

        await viewModel.LoadMoreLifecyclePageCommand.ExecuteAsync(null);

        Assert.Equal(65, viewModel.Items.Count);
        Assert.False(viewModel.HasMoreLifecycleItems);
        Assert.DoesNotContain(
            viewModel.Items,
            item => item.Id == missingId);
        Guid finalPageId = viewModel.Items[^1].Id;
        viewModel.Selection.ReplaceFromGrid(
            [viewModel.Items[^1]],
            viewModel.Items);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(65, viewModel.Items.Count);
        Assert.Equal(
            [finalPageId],
            viewModel.Selection.SelectedIds);
        Assert.Contains(
            viewModel.Items,
            item => item.Id == finalPageId);

        await viewModel.ApplySavedViewFilterAsync(
            viewModel.Filter.AppliedQuery,
            TestContext.Current.CancellationToken);

        Assert.Equal(65, viewModel.Items.Count);
        Assert.False(viewModel.HasMoreLifecycleItems);

        await viewModel.ApplyFilterAsync(
            viewModel.Filter.AppliedQuery,
            TestContext.Current.CancellationToken);

        Assert.Equal(64, viewModel.Items.Count);
        Assert.True(viewModel.HasMoreLifecycleItems);
        Assert.Equal(
            LibraryMediaFilter.EBook,
            viewModel.Filter.AppliedQuery.Media);
    }

    [Theory]
    [InlineData(
        LibraryMediaFilter.Video,
        MediaKind.Video,
        "video",
        "mp4")]
    [InlineData(
        LibraryMediaFilter.Comic,
        MediaKind.Comic,
        "comic",
        "cbz")]
    [InlineData(
        LibraryMediaFilter.Software,
        MediaKind.Software,
        "software",
        "zip")]
    public async Task
        RealSqlite_active_basic_category_pages_and_second_page_selects_inspector(
            LibraryMediaFilter mediaFilter,
            MediaKind mediaKind,
            string filenameStem,
            string extension)
    {
        await using var connection =
            new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(connection)
            .Options;
        var factory = new Factory(options);
        string missingPath = $"{filenameStem}-missing.{extension}";
        Guid[] visibleIds = Enumerable.Range(1, 65)
            .Select(index => Guid.Parse(
                $"40000000-0000-0000-0000-{index:D12}"))
            .ToArray();
        Guid missingId = Guid.Parse(
            "40000000-0000-0000-0000-000000009999");
        await using (MediaDesktopDbContext context =
            await ((IDbContextFactory<MediaDesktopDbContext>)factory)
                .CreateDbContextAsync(
                    TestContext.Current.CancellationToken))
        {
            await context.Database.EnsureCreatedAsync(
                TestContext.Current.CancellationToken);
            for (int index = 0; index < visibleIds.Length; index++)
            {
                MediaAssetRow row = ActiveMediaRow(
                    visibleIds[index],
                    index == visibleIds.Length - 1
                        ? $"{filenameStem}-second-page.{extension}"
                        : $"{filenameStem}-{index:D3}.{extension}",
                    mediaKind,
                    index + 1,
                    DateTimeOffset.UnixEpoch.AddMinutes(500 - index));
                row.DisplayName = index == 0 || index == visibleIds.Length - 1
                    ? $"{filenameStem} duplicate"
                    : $"{filenameStem} {index:D3}";
                if (mediaKind == MediaKind.Software)
                {
                    row.StorageRoot = LibraryStorageRoot.Software;
                }

                context.MediaAssets.Add(row);
            }

            MediaKind[] otherKinds =
            [
                .. new[]
                {
                    MediaKind.Image,
                    MediaKind.Video,
                    MediaKind.Comic,
                    MediaKind.Audio,
                    MediaKind.Software,
                    MediaKind.EBook
                }.Where(kind => kind != mediaKind)
            ];
            for (int index = 0; index < otherKinds.Length; index++)
            {
                MediaKind otherKind = otherKinds[index];
                MediaAssetRow other = ActiveMediaRow(
                    Guid.Parse(
                        $"50000000-0000-0000-0000-{index + 1:D12}"),
                    $"other-{otherKind}-{index:D2}.bin",
                    otherKind,
                    900 + index,
                    DateTimeOffset.UnixEpoch.AddMinutes(2000 + index));
                if (otherKind == MediaKind.Software)
                {
                    other.StorageRoot = LibraryStorageRoot.Software;
                }

                context.MediaAssets.Add(other);
            }

            MediaAssetRow missing = ActiveMediaRow(
                missingId,
                missingPath,
                mediaKind,
                999,
                DateTimeOffset.UnixEpoch.AddMinutes(3000));
            if (mediaKind == MediaKind.Software)
            {
                missing.StorageRoot = LibraryStorageRoot.Software;
            }

            context.MediaAssets.Add(missing);
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        var store = new EfLibraryQueryStore(factory);
        var settings = new FixedSettingsStore(@"C:\library");
        var probe = new FixedAvailabilityProbe(
            new Dictionary<string, LibraryAssetAvailability>(
                StringComparer.Ordinal)
            {
                [missingPath] = LibraryAssetAvailability.ConfirmedMissing
            });
        var roots = new FixedStorageRootProvider(
            @"C:\library",
            @"C:\software");
        var innerLibrary = new LibraryQueryService(
            store,
            settings,
            probe,
            roots);
        var library = new CountingLibraryQueryService(innerLibrary);
        var paged = new LibraryPagedQueryService(
            store,
            settings,
            probe,
            roots);
        LibraryFilterViewModel filter = ActiveFilter(mediaFilter);
        LibraryViewModel viewModel = CreateViewModel(
            library,
            paged,
            filter,
            previewResolver: new UnavailableVideoPreviewResolver());

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Guid[] expected = [.. visibleIds];
        Assert.Equal(64, viewModel.Items.Count);
        Assert.True(viewModel.HasMoreLifecycleItems);
        Assert.Equal(
            expected.Take(64),
            viewModel.Items.Select(item => item.Id));
        Assert.All(
            viewModel.Items,
            item => Assert.Equal(mediaKind, item.Card.MediaKind));
        Assert.Equal(0, library.SearchCalls);

        await viewModel.LoadMoreLifecyclePageCommand.ExecuteAsync(null);

        Assert.Equal(
            expected,
            viewModel.Items.Select(item => item.Id));
        Assert.False(viewModel.HasMoreLifecycleItems);
        Assert.Equal(0, library.SearchCalls);
        LibraryCardViewModel secondPage = viewModel.Items[^1];
        Assert.Equal(viewModel.Items[0].DisplayName, secondPage.DisplayName);
        Assert.NotEqual(viewModel.Items[0].ActualFilename, secondPage.ActualFilename);
        viewModel.Selection.ReplaceFromGrid(
            [secondPage],
            viewModel.Items);

        await viewModel.SelectAsync(
            secondPage,
            TestContext.Current.CancellationToken);

        Assert.Equal(secondPage.Id, viewModel.SelectedItem?.Id);
        Assert.Equal(secondPage.Id, viewModel.Inspector.AssetId);
        Assert.Equal(mediaKind, viewModel.Inspector.MediaKind);
        Assert.Equal(
            secondPage.Card.DisplayName,
            viewModel.Inspector.DisplayName);
        Assert.Equal(
            secondPage.Card.ActualFilename,
            viewModel.Inspector.ActualFilename);
        Assert.Equal(0, library.SearchCalls);
    }

    [Fact]
    public async Task
        Active_ebook_paged_refresh_preserves_the_selected_second_page_identity()
    {
        LibraryAssetDto a = ActiveEBookAsset(1, "A");
        LibraryAssetDto c = ActiveEBookAsset(3, "C");
        LibraryAssetDto d = ActiveEBookAsset(4, "D");
        LibraryAssetDto f = ActiveEBookAsset(6, "F");
        LibraryAssetDto g = ActiveEBookAsset(7, "G");
        LibraryAssetDto i = ActiveEBookAsset(9, "I");
        LibraryAssetDto j = ActiveEBookAsset(10, "J");
        var paged = new FixedRawPagedActiveEBookService(
            [a, c, d],
            [f, g, i],
            [j]);
        var library = new FixedEBookLibraryQueryService(
            [a, c, d, f, g, i, j]);
        LibraryViewModel viewModel = CreateViewModel(
            library,
            paged,
            ActiveFilter(LibraryMediaFilter.EBook));

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal([a.Id, c.Id, d.Id], viewModel.Items.Select(item => item.Id));
        Assert.True(viewModel.HasMoreLifecycleItems);

        await viewModel.LoadMoreLifecyclePageCommand.ExecuteAsync(null);

        Assert.Equal(
            [a.Id, c.Id, d.Id, f.Id, g.Id, i.Id],
            viewModel.Items.Select(item => item.Id));
        Assert.Single(
            viewModel.Items
                .Select(item => item.Card.DisplayName)
                .Distinct(StringComparer.Ordinal));
        LibraryCardViewModel selected =
            viewModel.Items.Single(item => item.Id == f.Id);
        viewModel.Selection.ReplaceFromGrid(
            [selected],
            viewModel.Items);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(
            [a.Id, c.Id, d.Id, f.Id, g.Id, i.Id],
            viewModel.Items.Select(item => item.Id));
        Assert.Equal([f.Id], viewModel.Selection.SelectedIds);
        Assert.Same(
            selected,
            viewModel.Items.Single(item => item.Id == f.Id));
        Assert.Equal(0, library.FullSearchCalls);
        Assert.Equal([0, 5, 0, 5], paged.RequestedOffsets.ToArray());
    }

    [Fact]
    public async Task Active_ebook_with_search_keeps_the_existing_full_query()
    {
        LibraryAssetDto book = ActiveEBookAsset(1, "Search");
        var paged = new UnexpectedPagedQueryService();
        var library = new FixedEBookLibraryQueryService([book]);
        LibraryFilterViewModel filter = ActiveFilter(
            LibraryMediaFilter.EBook);
        filter.SetAppliedQuery(
            filter.BuildSearchQuery("Search"));
        LibraryViewModel viewModel = CreateViewModel(
            library,
            paged,
            filter);

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.Single(viewModel.Items);
        Assert.Equal(1, library.FullSearchCalls);
        Assert.Equal(0, paged.CallCount);
        Assert.False(viewModel.HasMoreLifecycleItems);
    }

    [Theory]
    [InlineData(true, 1, true)]
    [InlineData(true, 0, false)]
    [InlineData(false, 1, false)]
    [InlineData(false, 0, false)]
    public async Task
        Active_audio_paged_browse_reaches_66_and_play_selected_uses_complete_query(
            bool available, long detailVersion, bool canPlay)
    {
        await using var connection =
            new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(connection)
            .Options;
        var factory = new Factory(options);
        Guid firstVisibleId = Guid.Parse(
            "10000000-0000-0000-0000-000000000001");
        Guid lastVisibleId = Guid.Parse(
            "10000000-0000-0000-0000-000000000066");
        var missingPaths = Enumerable.Range(0, 5)
            .Select(index => $"missing-audio-{index:D2}.mp3")
            .ToArray();
        var availability = missingPaths.ToDictionary(
            path => path, _ => LibraryAssetAvailability.ConfirmedMissing, StringComparer.Ordinal);
        await using (MediaDesktopDbContext context =
            await ((IDbContextFactory<MediaDesktopDbContext>)factory)
                .CreateDbContextAsync(
                    TestContext.Current.CancellationToken))
        {
            await context.Database.EnsureCreatedAsync(
                TestContext.Current.CancellationToken);
            for (int index = 0; index < 5; index++)
            {
                context.MediaAssets.Add(ActiveMediaRow(
                    Guid.Parse(
                        $"20000000-0000-0000-0000-{index + 1:D12}"),
                    missingPaths[index],
                    MediaKind.Audio,
                    200 + index,
                    DateTimeOffset.UnixEpoch.AddMinutes(1000 + index)));
            }
            for (int index = 0; index < 3; index++)
            {
                context.MediaAssets.Add(ActiveMediaRow(
                    Guid.Parse(
                        $"30000000-0000-0000-0000-{index + 1:D12}"),
                    $"mixed-image-{index:D2}.png",
                    MediaKind.Image,
                    300 + index,
                    DateTimeOffset.UnixEpoch.AddMinutes(900 + index)));
            }
            for (int index = 0; index < 66; index++)
            {
                int ordinal = index + 1;
                MediaAssetRow row = ActiveMediaRow(
                    Guid.Parse(
                        $"10000000-0000-0000-0000-{ordinal:D12}"),
                    index == 0 ? "first-page.mp3" :
                        index == 65 ? "last-page.mp3" :
                        $"track-{index:D3}.mp3",
                    MediaKind.Audio,
                    ordinal,
                    DateTimeOffset.UnixEpoch.AddMinutes(500 - index));
                row.DisplayName = index == 0
                    ? "First-page track"
                    : "Same Horizon";
                if (available)
                    availability[row.RelativePath] = LibraryAssetAvailability.Available;
                context.MediaAssets.Add(row);
            }
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        var store = new EfLibraryQueryStore(factory);
        var settings = new FixedSettingsStore(@"C:\library");
        var probe = new FixedAvailabilityProbe(availability);
        var innerLibrary =
            new LibraryQueryService(store, settings, probe);
        LibraryAssetDto selectedCard = ActiveMediaAsset(
            1,
            MediaKind.Audio,
            "first-page.mp3") with
        {
            Id = firstVisibleId,
            MetadataVersion = detailVersion,
            DisplayName = "First-page track"
        };
        var library = new AudioDetailsLibraryQueryService(
            innerLibrary,
            firstVisibleId,
            selectedCard);
        var paged =
            new LibraryPagedQueryService(store, settings, probe);
        var adapter = new FakeAudioPlaybackAdapter();
        var session = new AudioPlaybackSession(
            new FakeAudioSourceAccess(),
            adapter,
            store: null,
            shuffleRandom: new Random(1));
        var audio = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new FixedAudioSessionProvider(session));
        LibraryViewModel viewModel = CreateViewModel(
            library,
            paged,
            ActiveFilter(LibraryMediaFilter.Audio),
            audioPlayer: audio);

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(64, viewModel.Items.Count);
        Assert.True(viewModel.HasMoreLifecycleItems);
        Assert.Equal(firstVisibleId, viewModel.Items[0].Id);
        Assert.DoesNotContain(
            viewModel.Items,
            item => item.Id == lastVisibleId);

        LibraryCardViewModel selected =
            viewModel.Items.Single(item => item.Id == firstVisibleId);
        viewModel.Selection.ReplaceFromGrid(
            [selected],
            viewModel.Items);
        await viewModel.SelectAsync(
            selected,
            TestContext.Current.CancellationToken);
        Assert.Equal(available ? LibraryAssetAvailability.Available : LibraryAssetAvailability.Unknown,
            selected.Card.Availability);
        Assert.Equal(canPlay, audio.CanPlaySelected);
        Assert.Equal(canPlay, audio.PlaySelectedCommand.CanExecute(null));
        await audio.PlaySelectedCommand.ExecuteAsync(null);
        if (!canPlay)
        {
            Assert.Equal(0, library.FullSearchCalls);
            Assert.Empty(session.GetState().Queue.Entries);
            Assert.Equal(0, adapter.PlayCalls);
            return;
        }

        Assert.Equal(1, library.FullSearchCalls);
        Assert.Equal(
            Enumerable.Range(1, 66)
                .Select(index => Guid.Parse(
                    $"10000000-0000-0000-0000-{index:D12}")),
            session.GetState().Queue.Entries
                .Select(entry => entry.EntryId));
        Assert.Equal(
            firstVisibleId,
            session.GetState().Queue.CurrentEntryId);
        Assert.Equal(64, viewModel.Items.Count);
        AudioSessionState beforeLoadMore = session.GetState();
        int playCallsBeforeLoadMore = adapter.PlayCalls;

        await viewModel.LoadMoreLifecyclePageCommand
            .ExecuteAsync(null);

        AudioSessionState afterLoadMore = session.GetState();
        Assert.Equal(66, viewModel.Items.Count);
        Assert.Equal(lastVisibleId, viewModel.Items[^1].Id);
        Assert.False(viewModel.HasMoreLifecycleItems);
        Assert.Equal(
            beforeLoadMore.QueueRevision,
            afterLoadMore.QueueRevision);
        Assert.Equal(
            beforeLoadMore.Queue.Entries.Select(entry => entry.EntryId),
            afterLoadMore.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(
            beforeLoadMore.Queue.CurrentEntryId,
            afterLoadMore.Queue.CurrentEntryId);
        Assert.Equal(beforeLoadMore.State, afterLoadMore.State);
        Assert.Equal(beforeLoadMore.Position, afterLoadMore.Position);
        Assert.Equal(playCallsBeforeLoadMore, adapter.PlayCalls);
    }

    [Fact]
    public async Task
        Active_audio_batch_append_across_loaded_pages_uses_query_order_and_stays_paused()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        Guid firstId = Guid.Parse(
            "44000000-0000-0000-0000-000000000001");
        Guid secondId = Guid.Parse(
            "44000000-0000-0000-0000-000000000002");
        Guid thirdId = Guid.Parse(
            "44000000-0000-0000-0000-000000000003");
        Guid fourthId = Guid.Parse(
            "44000000-0000-0000-0000-000000000004");
        LibraryAssetDto[] firstPage =
        [
            ActiveMediaAsset(
                1,
                MediaKind.Audio,
                "same-a.mp3") with
            {
                Id = firstId,
                DisplayName = "Same Horizon"
            },
            ActiveMediaAsset(
                2,
                MediaKind.Audio,
                "same-b.mp3") with
            {
                Id = secondId,
                DisplayName = "Same Horizon"
            }
        ];
        LibraryAssetDto[] secondPage =
        [
            ActiveMediaAsset(
                3,
                MediaKind.Audio,
                "middle.mp3") with
            {
                Id = thirdId,
                DisplayName = "Middle Track"
            },
            ActiveMediaAsset(
                4,
                MediaKind.Audio,
                "last.mp3") with
            {
                Id = fourthId,
                DisplayName = "Same Horizon"
            }
        ];
        var innerLibrary =
            new SingleLibraryQueryService(firstPage[0]);
        var library = new AudioDetailsLibraryQueryService(
            innerLibrary,
            firstId,
            firstPage[0]);
        var paged = new FixedAudioBatchPagedService(
            firstPage,
            secondPage);
        var adapter = new FakeAudioPlaybackAdapter();
        var session = new AudioPlaybackSession(
            new FakeAudioSourceAccess(),
            adapter,
            store: null,
            shuffleRandom: new Random(1));
        var audio = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new FixedAudioSessionProvider(session));
        LibraryViewModel viewModel = CreateViewModel(
            library,
            paged,
            ActiveFilter(LibraryMediaFilter.Audio),
            audioPlayer: audio);

        await viewModel.LoadAsync(token);

        Assert.Equal(2, viewModel.Items.Count);
        Assert.True(viewModel.HasMoreLifecycleItems);
        Assert.Equal(0, library.FullSearchCalls);

        await viewModel.LoadMoreLifecyclePageCommand
            .ExecuteAsync(null);

        Assert.Equal(
            [firstId, secondId, thirdId, fourthId],
            viewModel.Items.Select(item => item.Id));
        Assert.False(viewModel.HasMoreLifecycleItems);
        Assert.Equal(0, library.FullSearchCalls);
        LibraryCardViewModel first = viewModel.Items.Single(
            item => item.Id == firstId);
        LibraryCardViewModel fourth = viewModel.Items.Single(
            item => item.Id == fourthId);
        viewModel.ReplaceSelectionFromGrid([fourth, first]);

        Assert.Equal(
            [firstId, fourthId],
            viewModel.Selection.SelectedIds);
        Assert.True(viewModel.CanAppendSelectedAudioToQueue);
        await viewModel.AppendSelectedAudioToQueueCommand
            .ExecuteAsync(null)
            .WaitAsync(TimeSpan.FromSeconds(5), token);

        AudioSessionState state = session.GetState();
        Assert.Equal(
            [firstId, fourthId],
            state.Queue.Entries.Select(entry => entry.EntryId));
        Assert.Equal(firstId, state.Queue.CurrentEntryId);
        Assert.Equal(AudioPlaybackState.Paused, state.State);
        Assert.Null(state.Position);
        Assert.Equal(0, adapter.PlayCalls);
        Assert.Equal(0, library.FullSearchCalls);
        Assert.Equal(
            [firstId, fourthId],
            viewModel.Selection.SelectedIds);
        Assert.Equal(4, viewModel.Items.Count);
        Assert.Equal(
            Visibility.Visible,
            viewModel.BatchAudioAppendStatusVisibility);
        await using AudioPlaybackSession dispose = session;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Active_default_refresh_updates_audio_queue_source_after_library_grows(
        bool configured)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(connection)
            .Options;
        var factory = new Factory(options);
        Guid firstAudioId = Guid.Parse(
            "00000000-0000-0000-0000-000000000001");
        Guid laterAudioId = Guid.Parse(
            "00000000-0000-0000-0000-000000000065");
        await using (MediaDesktopDbContext context =
            await ((IDbContextFactory<MediaDesktopDbContext>)factory)
                .CreateDbContextAsync(
                    TestContext.Current.CancellationToken))
        {
            await context.Database.EnsureCreatedAsync(
                TestContext.Current.CancellationToken);
            context.MediaAssets.Add(ActiveMediaRow(
                firstAudioId,
                "first-page.mp3",
                MediaKind.Audio,
                1,
                DateTimeOffset.UnixEpoch.AddMinutes(100)));
            for (int index = 0; index < 63; index++)
            {
                context.MediaAssets.Add(ActiveMediaRow(
                    Guid.Parse(
                        $"00000000-0000-0000-0000-{index + 2:D12}"),
                    $"image-{index:D3}.png",
                    MediaKind.Image,
                    index,
                    DateTimeOffset.UnixEpoch
                        .AddMinutes(50)
                        .AddSeconds(index)));
            }
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        var store = new EfLibraryQueryStore(factory);
        var settings = new FixedSettingsStore(configured ? @"C:\library" : null);
        var probe = new FixedAvailabilityProbe(new Dictionary<string, LibraryAssetAvailability>
        {
            ["first-page.mp3"] = LibraryAssetAvailability.Available,
            ["second-page.mp3"] = LibraryAssetAvailability.Available
        });
        var innerLibrary =
            new LibraryQueryService(store, settings, probe);
        var library = new AudioDetailsLibraryQueryService(
            innerLibrary,
            firstAudioId);
        var paged =
            new LibraryPagedQueryService(store, settings, probe);
        var session = new AudioPlaybackSession(
            new FakeAudioSourceAccess(),
            new FakeAudioPlaybackAdapter(),
            store: null,
            shuffleRandom: new Random(1));
        var audio = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new FixedAudioSessionProvider(session));
        LibraryViewModel viewModel = CreateViewModel(
            library,
            paged,
            audioPlayer: audio);

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(64, viewModel.Items.Count);
        Assert.False(viewModel.HasMoreLifecycleItems);
        LibraryCardViewModel selected =
            viewModel.Items.Single(item => item.Id == firstAudioId);
        viewModel.Selection.ReplaceFromGrid(
            [selected],
            viewModel.Items);
        await viewModel.SelectAsync(
            selected,
            TestContext.Current.CancellationToken);
        Assert.True(audio.HasSelectedTrack);
        Assert.Equal(0, library.FullSearchCalls);

        await using (MediaDesktopDbContext context =
            await ((IDbContextFactory<MediaDesktopDbContext>)factory)
                .CreateDbContextAsync(
                    TestContext.Current.CancellationToken))
        {
            context.MediaAssets.Add(ActiveMediaRow(
                laterAudioId,
                "second-page.mp3",
                MediaKind.Audio,
                65,
                DateTimeOffset.UnixEpoch.AddMinutes(10)));
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(64, viewModel.Items.Count);
        Assert.True(viewModel.HasMoreLifecycleItems);
        Assert.Equal(
            [firstAudioId],
            viewModel.Selection.SelectedIds);
        Assert.Equal(0, library.FullSearchCalls);

        Assert.Equal(configured, audio.CanPlaySelected);
        Assert.Equal(configured, audio.PlaySelectedCommand.CanExecute(null));
        await audio.PlaySelectedCommand.ExecuteAsync(null);
        if (!configured)
        {
            Assert.Equal(0, library.FullSearchCalls);
            Assert.Empty(session.GetState().Queue.Entries);
            return;
        }

        Assert.Equal(1, library.FullSearchCalls);
        Assert.Equal(
            [firstAudioId, laterAudioId],
            session.GetState().Queue.Entries
                .Select(entry => entry.EntryId));
        Assert.Equal(
            firstAudioId,
            session.GetState().Queue.CurrentEntryId);
    }

    [Fact]
    public async Task RealSqlite_saved_view_keeps_default_active_all_query_full_across_refresh()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(connection)
            .Options;
        var factory = new Factory(options);
        await using (MediaDesktopDbContext context =
            await ((IDbContextFactory<MediaDesktopDbContext>)factory)
                .CreateDbContextAsync(
                    TestContext.Current.CancellationToken))
        {
            await context.Database.EnsureCreatedAsync(
                TestContext.Current.CancellationToken);
            for (int index = 0; index < 65; index++)
            {
                context.MediaAssets.Add(ActiveMediaRow(
                    Guid.Parse(
                        $"00000000-0000-0000-0000-{index + 1:D12}"),
                    $"saved-view-{index:D3}.png",
                    MediaKind.Image,
                    index,
                    DateTimeOffset.UnixEpoch.AddSeconds(index)));
            }
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        var store = new EfLibraryQueryStore(factory);
        var settings = new FixedSettingsStore();
        var probe = new FixedAvailabilityProbe();
        var library = new LibraryQueryService(store, settings, probe);
        var paged = new LibraryPagedQueryService(store, settings, probe);
        LibraryViewModel viewModel = CreateViewModel(library, paged);

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);
        Assert.Equal(64, viewModel.Items.Count);
        Assert.True(viewModel.HasMoreLifecycleItems);

        await viewModel.ApplySavedViewFilterAsync(
            viewModel.Filter.AppliedQuery,
            TestContext.Current.CancellationToken);

        Assert.Equal(65, viewModel.Items.Count);
        Assert.False(viewModel.HasMoreLifecycleItems);

        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(65, viewModel.Items.Count);
        Assert.False(viewModel.HasMoreLifecycleItems);
    }

    [Fact]
    public async Task RealSqlite_active_image_filter_pages_and_preserves_multi_selection()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(connection)
            .Options;
        var factory = new Factory(options);
        await using (MediaDesktopDbContext context =
            await ((IDbContextFactory<MediaDesktopDbContext>)factory)
                .CreateDbContextAsync(
                    TestContext.Current.CancellationToken))
        {
            await context.Database.EnsureCreatedAsync(
                TestContext.Current.CancellationToken);
            for (int index = 0; index < 65; index++)
            {
                context.MediaAssets.Add(ActiveImageRow(
                    Guid.Parse(
                        $"00000000-0000-0000-0000-{index + 1:D12}"),
                    $"active-image-{index:D3}.png",
                    index));
            }
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        var store = new EfLibraryQueryStore(factory);
        var settings = new FixedSettingsStore();
        var probe = new FixedAvailabilityProbe();
        var library = new LibraryQueryService(store, settings, probe);
        var paged = new LibraryPagedQueryService(store, settings, probe);
        LibraryFilterViewModel filter = ActiveImageFilter();
        LibraryViewModel viewModel = CreateViewModel(
            library,
            paged,
            filter);

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.Equal(64, viewModel.Items.Count);
        Assert.True(viewModel.HasMoreLifecycleItems);
        Assert.Equal(
            Visibility.Visible,
            viewModel.LifecycleLoadMoreVisibility);
        Assert.Equal(LibraryLifecycleState.Active, filter.AppliedQuery.LifecycleState);
        Assert.Equal(LibraryMediaFilter.Image, filter.AppliedQuery.Media);
        LibraryViewModel.LifecycleSelectAllTicket ticket =
            viewModel.CaptureLifecycleSelectAllTicket();

        Assert.True(await viewModel.LoadAllLifecycleItemsAsync(
            TestContext.Current.CancellationToken));
        Assert.Equal(65, viewModel.Items.Count);
        Assert.True(viewModel.IsLifecycleSelectAllTicketCurrent(ticket));
        Assert.False(viewModel.HasMoreLifecycleItems);

        Guid firstId = viewModel.Items[0].Id;
        Guid lastId = viewModel.Items[64].Id;
        viewModel.Selection.ReplaceFromGrid(
            [viewModel.Items[0], viewModel.Items[64]],
            viewModel.Items);
        await viewModel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(
            [firstId, lastId],
            viewModel.Selection.SelectedIds);
        Assert.Equal(65, viewModel.Items.Count);
        Assert.False(viewModel.IsLifecycleSelectAllTicketCurrent(ticket));
    }

    [Fact]
    public async Task Active_image_second_page_selection_can_open_an_all_media_search_target()
    {
        LibraryAssetDto first = ActiveImageAsset(71);
        LibraryAssetDto second = ActiveImageAsset(72);
        LibraryAssetDto audio = ActiveMediaAsset(73, MediaKind.Audio, "track.mp3");
        var paged = new FixedTwoPageActiveImageService(first, second);
        var library = new SwitchableLibraryQueryService(audio);
        LibraryViewModel viewModel = CreateViewModel(
            library,
            paged,
            ActiveImageFilter());

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);
        Assert.Single(viewModel.Items);
        Assert.True(viewModel.HasMoreLifecycleItems);
        await viewModel.LoadMoreLifecyclePageCommand.ExecuteAsync(null);
        Assert.Equal(2, viewModel.Items.Count);
        viewModel.Selection.ReplaceFromGrid(
            [viewModel.Items[1]],
            viewModel.Items);

        bool opened = await viewModel.OpenSearchTargetAsync(
            audio.Id,
            TestContext.Current.CancellationToken);

        Assert.True(opened);
        Assert.Equal(LibraryMediaFilter.All, library.LastQuery?.Media);
        Assert.Equal(LibraryMediaFilter.All, viewModel.Filter.AppliedQuery.Media);
        Assert.Equal(audio.Id, viewModel.SelectedItem?.Id);
        Assert.Equal(audio.Id, viewModel.Inspector.AssetId);
    }

    [Fact]
    public async Task Active_default_search_target_outside_first_page_loads_the_full_query()
    {
        LibraryAssetDto first = ActiveImageAsset(81);
        LibraryAssetDto target =
            ActiveMediaAsset(82, MediaKind.Audio, "track.mp3");
        var paged = new FixedDefaultTwoPageService(first, target);
        var library = new SwitchableLibraryQueryService(target);
        LibraryViewModel viewModel = CreateViewModel(library, paged);

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);
        Assert.Single(viewModel.Items);
        Assert.True(viewModel.HasMoreLifecycleItems);
        Assert.DoesNotContain(
            viewModel.Items,
            item => item.Id == target.Id);

        bool opened = await viewModel.OpenSearchTargetAsync(
            target.Id,
            TestContext.Current.CancellationToken);

        Assert.True(opened);
        Assert.Equal(LibraryLifecycleState.Active, library.LastQuery?.LifecycleState);
        Assert.Equal(LibraryMediaFilter.All, library.LastQuery?.Media);
        Assert.Equal(target.Id, viewModel.SelectedItem?.Id);
        Assert.Equal(target.Id, viewModel.Inspector.AssetId);
        Assert.False(viewModel.HasMoreLifecycleItems);
    }

    [Fact]
    public async Task Query_change_during_delayed_page_prevents_late_append()
    {
        LibraryAssetDto first = ArchivedAsset(1);
        var paged = new DelayedSecondPageService(first);
        LibraryFilterViewModel filter = ArchivedFilter();
        LibraryViewModel viewModel = CreateViewModel(
            new ThrowingLibraryQueryService(),
            paged,
            filter);
        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);
        Assert.Single(viewModel.Items);
        Assert.True(viewModel.HasMoreLifecycleItems);

        Task<bool> loadAll = viewModel.LoadAllLifecycleItemsAsync(
            TestContext.Current.CancellationToken);
        await paged.SecondPageStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        filter.SetAppliedQuery(
            filter.AppliedQuery with
            {
                LifecycleState = LibraryLifecycleState.Removed
            });
        paged.ReleaseSecondPage();
        Assert.False(await loadAll);

        Assert.Single(viewModel.Items);
        Assert.False(viewModel.HasMoreLifecycleItems);
        Assert.Empty(viewModel.Selection.SelectedIds);
    }

    [Fact]
    public async Task Active_default_query_change_during_delayed_page_prevents_late_append()
    {
        LibraryAssetDto first = ActiveImageAsset(91);
        var paged = new DelayedSecondPageService(first);
        LibraryViewModel viewModel = CreateViewModel(
            new ThrowingLibraryQueryService(),
            paged);
        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);
        Assert.Single(viewModel.Items);
        Assert.True(viewModel.HasMoreLifecycleItems);

        Task<bool> loadAll = viewModel.LoadAllLifecycleItemsAsync(
            TestContext.Current.CancellationToken);
        await paged.SecondPageStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        LibraryFilterViewModel filter = viewModel.Filter;
        filter.SetAppliedQuery(
            filter.AppliedQuery with
            {
                Media = LibraryMediaFilter.Audio
            });
        paged.ReleaseSecondPage();

        Assert.False(await loadAll);
        Assert.Single(viewModel.Items);
        Assert.Equal(first.Id, viewModel.Items[0].Id);
        Assert.False(viewModel.HasMoreLifecycleItems);
    }

    [Fact]
    public async Task Active_default_page_cancellation_keeps_published_rows_unchanged()
    {
        LibraryAssetDto first = ActiveImageAsset(92);
        var paged = new DelayedSecondPageService(first);
        LibraryViewModel viewModel = CreateViewModel(
            new ThrowingLibraryQueryService(),
            paged);
        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);
        using var cancellation = new CancellationTokenSource();

        Task<bool> loadAll = viewModel.LoadAllLifecycleItemsAsync(
            cancellation.Token);
        await paged.SecondPageStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        cancellation.Cancel();

        Assert.False(await loadAll.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken));
        Assert.Single(viewModel.Items);
        Assert.Equal(first.Id, viewModel.Items[0].Id);
        Assert.True(viewModel.HasMoreLifecycleItems);
    }

    [Fact]
    public async Task Rejected_same_query_refresh_does_not_interrupt_inflight_append()
    {
        LibraryAssetDto first = ArchivedAsset(21);
        var paged = new DelayedSecondPageService(first);
        var refreshLoop = new ManualPageRefreshLoop();
        LibraryViewModel viewModel = CreateViewModel(
            new ThrowingLibraryQueryService(),
            paged,
            filter: ArchivedFilter(),
            pageRefresh: refreshLoop);
        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);
        viewModel.StartAutomaticRefresh();

        Task<bool> loadAll = viewModel.LoadAllLifecycleItemsAsync(
            TestContext.Current.CancellationToken);
        await paged.SecondPageStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        await refreshLoop.RunOnceAsync(
            TestContext.Current.CancellationToken);

        Assert.Single(viewModel.Items);
        Assert.True(viewModel.HasMoreLifecycleItems);
        paged.ReleaseSecondPage();
        Assert.True(await loadAll);
        Assert.Equal(2, viewModel.Items.Count);
        Assert.False(viewModel.HasMoreLifecycleItems);
    }

    [Fact]
    public async Task Active_default_second_page_failure_keeps_first_page_and_reports_error()
    {
        LibraryAssetDto first = ActiveImageAsset(41);
        var paged = new FailingSecondPageActiveDefaultService(first);
        LibraryViewModel viewModel = CreateViewModel(
            new ThrowingLibraryQueryService(),
            paged);
        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);
        Assert.Single(viewModel.Items);
        Assert.True(viewModel.HasMoreLifecycleItems);

        await viewModel.LoadMoreLifecyclePageCommand.ExecuteAsync(null);

        Assert.Single(viewModel.Items);
        Assert.Equal(first.Id, viewModel.Items[0].Id);
        Assert.True(viewModel.HasMoreLifecycleItems);
        Assert.False(string.IsNullOrWhiteSpace(
            viewModel.StatusMessage));
    }

    [Fact]
    public async Task Select_all_ticket_survives_page_append_and_expires_on_refresh()
    {
        LibraryAssetDto first = ArchivedAsset(51);
        var paged = new DelayedSecondPageService(first);
        LibraryFilterViewModel filter = ArchivedFilter();
        LibraryViewModel viewModel = CreateViewModel(
            new ThrowingLibraryQueryService(),
            paged,
            filter);
        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);
        LibraryViewModel.LifecycleSelectAllTicket ticket =
            viewModel.CaptureLifecycleSelectAllTicket();
        Assert.True(viewModel.IsLifecycleSelectAllTicketCurrent(ticket));

        Task loadMore =
            viewModel.LoadMoreLifecyclePageCommand.ExecuteAsync(null);
        await paged.SecondPageStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        paged.ReleaseSecondPage();
        await loadMore.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(viewModel.IsLifecycleSelectAllTicketCurrent(ticket));
        await viewModel.RefreshCommand.ExecuteAsync(null);
        Assert.False(viewModel.IsLifecycleSelectAllTicketCurrent(ticket));
    }

    [Fact]
    public async Task Leaving_page_during_delayed_append_keeps_existing_rows()
    {
        LibraryAssetDto first = ArchivedAsset(11);
        var paged = new DelayedSecondPageService(first);
        LibraryFilterViewModel filter = ArchivedFilter();
        LibraryViewModel viewModel = CreateViewModel(
            new ThrowingLibraryQueryService(),
            paged,
            filter);
        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Task<bool> loadAll = viewModel.LoadAllLifecycleItemsAsync(
            TestContext.Current.CancellationToken);
        await paged.SecondPageStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        await viewModel.StopAutomaticRefreshAsync();
        paged.ReleaseSecondPage();
        Assert.False(await loadAll);

        Assert.Single(viewModel.Items);
        Assert.Equal(first.Id, viewModel.Items[0].Id);
        Assert.False(viewModel.HasMoreLifecycleItems);
        Assert.Empty(viewModel.Selection.SelectedIds);
    }

    [Fact]
    public void Source_binds_a_real_consumer_and_preserves_select_all_meaning()
    {
        string root = RepositoryRoot();
        string xaml = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Pages",
            "LibraryPage.xaml"));
        string codeBehind = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Pages",
            "LibraryPage.xaml.cs"));
        string viewModel = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Pages",
            "LibraryViewModel.cs"));
        string englishResources = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Strings",
            "en-US",
            "Resources.resw"));
        string chineseResources = File.ReadAllText(Path.Combine(
            root,
            "apps",
            "media-desktop",
            "src",
            "TraceFold.Media.Desktop",
            "Strings",
            "zh-Hans",
            "Resources.resw"));

        Assert.Contains(
            "AutomationProperties.AutomationId=\"LibraryLoadMoreButton\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "AutomationProperties.Name=\"加载当前列表的更多记录\"",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "<value>Load more records in the current list</value>",
            englishResources,
            StringComparison.Ordinal);
        Assert.Contains(
            "<value>加载当前列表的更多记录</value>",
            chineseResources,
            StringComparison.Ordinal);
        Assert.Contains(
            "Command=\"{x:Bind ViewModel.LoadMoreLifecyclePageCommand",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "Visibility=\"{x:Bind ViewModel.LifecycleLoadMoreVisibility",
            xaml,
            StringComparison.Ordinal);
        int loadAllIndex = codeBehind.IndexOf(
            "await ViewModel.LoadAllLifecycleItemsAsync",
            StringComparison.Ordinal);
        int selectAllIndex = codeBehind.IndexOf(
            "LibraryGrid.SelectAll();",
            StringComparison.Ordinal);
        int ticketCaptureIndex = codeBehind.IndexOf(
            "CaptureLifecycleSelectAllTicket",
            StringComparison.Ordinal);
        Assert.True(loadAllIndex >= 0);
        Assert.True(ticketCaptureIndex >= 0);
        Assert.True(ticketCaptureIndex < loadAllIndex);
        Assert.True(selectAllIndex > loadAllIndex);
        string selectAllGuard = codeBehind[
            loadAllIndex..selectAllIndex];
        Assert.Contains("return;", selectAllGuard, StringComparison.Ordinal);
        Assert.Contains(
            "IsLifecycleSelectAllTicketCurrent",
            selectAllGuard,
            StringComparison.Ordinal);
        Assert.Contains(
            "UsesPagedBrowseQuery(Filter.AppliedQuery)",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "IsUnrestrictedActiveMediaBrowse(",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryMediaFilter.EBook",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryMediaFilter.Video",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryMediaFilter.Comic",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "LibraryMediaFilter.Software",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "query.Media == LibraryMediaFilter.Image",
            viewModel,
            StringComparison.Ordinal);
        Assert.Contains(
            "CreateAudioQueueLoader(query)",
            viewModel,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Active_default_query_uses_the_paged_service()
    {
        LibraryAssetDto active = ArchivedAsset(31) with
        {
            LifecycleState = LibraryLifecycleState.Active
        };
        var paged = new SinglePageActiveDefaultService(active);
        LibraryViewModel viewModel = CreateViewModel(
            new ThrowingLibraryQueryService(),
            paged);

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.Single(viewModel.Items);
        Assert.Equal(active.Id, viewModel.Items[0].Id);
        Assert.Equal(1, paged.CallCount);
        Assert.False(viewModel.HasMoreLifecycleItems);
    }

    [Fact]
    public async Task Active_audio_filter_uses_unrestricted_paged_browse()
    {
        LibraryAssetDto active = ActiveMediaAsset(32, MediaKind.Audio, "track.mp3");
        var paged = new SinglePageActiveDefaultService(
            active,
            LibraryMediaFilter.Audio);
        LibraryViewModel viewModel = CreateViewModel(
            new ThrowingLibraryQueryService(),
            paged,
            ActiveFilter(LibraryMediaFilter.Audio));

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.Single(viewModel.Items);
        Assert.Equal(active.Id, viewModel.Items[0].Id);
        Assert.Equal(1, paged.CallCount);
        Assert.False(viewModel.HasMoreLifecycleItems);
    }

    [Fact]
    public async Task Active_audio_search_keeps_the_full_query_service()
    {
        LibraryAssetDto active =
            ActiveMediaAsset(33, MediaKind.Audio, "track.mp3");
        var paged = new ThrowIfCalledPagedQueryService();
        LibraryFilterViewModel filter =
            ActiveFilter(LibraryMediaFilter.Audio);
        filter.SetAppliedQuery(
            filter.BuildSearchQuery("Artist"));
        var library = new SingleLibraryQueryService(active);
        LibraryViewModel viewModel = CreateViewModel(
            library,
            paged,
            filter);

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.Single(viewModel.Items);
        Assert.Equal(active.Id, viewModel.Items[0].Id);
        Assert.Equal(0, paged.CallCount);
        Assert.False(viewModel.HasMoreLifecycleItems);
    }

    [Theory]
    [InlineData(LibraryMediaFilter.Video, MediaKind.Video, "clip.mp4")]
    [InlineData(LibraryMediaFilter.Comic, MediaKind.Comic, "book.cbz")]
    [InlineData(LibraryMediaFilter.Software, MediaKind.Software, "tool.zip")]
    public async Task
        Active_new_category_with_search_keeps_the_full_query_service(
            LibraryMediaFilter mediaFilter,
            MediaKind mediaKind,
            string filename)
    {
        LibraryAssetDto active =
            ActiveMediaAsset(34, mediaKind, filename);
        var paged = new ThrowIfCalledPagedQueryService();
        LibraryFilterViewModel filter = ActiveFilter(mediaFilter);
        filter.SetAppliedQuery(
            filter.BuildSearchQuery("Needle"));
        var library = new SingleLibraryQueryService(active);
        LibraryViewModel viewModel = CreateViewModel(
            library,
            paged,
            filter);

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.Single(viewModel.Items);
        Assert.Equal(active.Id, viewModel.Items[0].Id);
        Assert.Equal(0, paged.CallCount);
        Assert.False(viewModel.HasMoreLifecycleItems);
    }

    [Theory]
    [InlineData(LibraryMediaFilter.Video, MediaKind.Video, "clip.mp4")]
    [InlineData(LibraryMediaFilter.Comic, MediaKind.Comic, "book.cbz")]
    [InlineData(LibraryMediaFilter.Software, MediaKind.Software, "tool.zip")]
    public async Task
        Active_new_category_query_change_rejects_the_delayed_second_page(
            LibraryMediaFilter mediaFilter,
            MediaKind mediaKind,
            string filename)
    {
        LibraryAssetDto first =
            ActiveMediaAsset(35, mediaKind, filename);
        var paged = new DelayedSecondPageService(first);
        LibraryFilterViewModel filter = ActiveFilter(mediaFilter);
        LibraryViewModel viewModel = CreateViewModel(
            new ThrowingLibraryQueryService(),
            paged,
            filter);
        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Task<bool> loadAll = viewModel.LoadAllLifecycleItemsAsync(
            TestContext.Current.CancellationToken);
        await paged.SecondPageStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        filter.SetAppliedQuery(
            filter.AppliedQuery with
            {
                Media = LibraryMediaFilter.All
            });
        paged.ReleaseSecondPage();

        Assert.False(await loadAll);
        Assert.Single(viewModel.Items);
        Assert.Equal(first.Id, viewModel.Items[0].Id);
        Assert.False(viewModel.HasMoreLifecycleItems);
    }

    [Fact]
    public async Task Archived_query_falls_back_to_full_query_without_paged_service()
    {
        LibraryAssetDto archived = ArchivedAsset(41);
        LibraryViewModel viewModel = CreateViewModel(
            new SingleLibraryQueryService(archived),
            paged: null);

        await viewModel.LoadAsync(
            TestContext.Current.CancellationToken);

        Assert.Single(viewModel.Items);
        Assert.Equal(archived.Id, viewModel.Items[0].Id);
        Assert.False(viewModel.HasMoreLifecycleItems);
    }

    private static LibraryFilterViewModel ArchivedFilter()
    {
        var filter = new LibraryFilterViewModel(
            new EmptyTaxonomySearchService(),
            UiStringTestData.Library());
        filter.LifecycleState = LibraryLifecycleState.Archived;
        filter.ApplyDraft();
        return filter;
    }

    private static LibraryFilterViewModel ActiveImageFilter() =>
        ActiveFilter(LibraryMediaFilter.Image);

    private static LibraryFilterViewModel ActiveFilter(
        LibraryMediaFilter media)
    {
        var filter = new LibraryFilterViewModel(
            new EmptyTaxonomySearchService(),
            UiStringTestData.Library());
        filter.Media = media;
        filter.ApplyDraft();
        return filter;
    }

    private static LibraryViewModel CreateViewModel(
        ILibraryQueryService library,
        ILibraryPagedQueryService? paged,
        LibraryFilterViewModel? filter = null,
        IPageRefreshLoop? pageRefresh = null,
        AudioPlayerViewModel? audioPlayer = null,
        IMediaPreviewResolver? previewResolver = null)
    {
        IMediaPreviewResolver preview =
            previewResolver ?? Stub<IMediaPreviewResolver>();
        var metadata = new MetadataEditorViewModel(
            Stub<IMetadataEditorService>(),
            new ImmediateDebounceScheduler(),
            UiStringTestData.MetadataEditor());
        var selectedMissing = new LibraryMissingRecordsViewModel(
            UiStringTestData.Library());
        ILibraryBatchEditorService batch = Stub<ILibraryBatchEditorService>(
            (method, _) => method.Name == "get_UndoState"
                ? LibraryBatchUndoState.Unavailable
                : DefaultProxyResult(method));
        IExplicitComicFolderImportService comicImport =
            Stub<IExplicitComicFolderImportService>(
                (method, _) => method.Name == "get_CoordinationStatus"
                    ? InboxExclusiveWorkStatus.Idle
                    : DefaultProxyResult(method));
        return new LibraryViewModel(
            library,
            new EmptyMissingRecordService(),
            new FixedSortPreferenceService(),
            new LibrarySelectionViewModel(),
            selectedMissing,
            filter ?? new LibraryFilterViewModel(
                new EmptyTaxonomySearchService(),
                UiStringTestData.Library()),
            new LibraryInspectorViewModel(metadata, preview),
            Stub<IAssetRevealService>(),
            preview,
            Stub<ILibraryBatchEditDialogService>(),
            Stub<ILibraryMissingRecordDialogService>(),
            batch,
            Stub<ILibraryActivityNotifier>(),
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            comicImport,
            Stub<IFolderPicker>(),
            Stub<IThumbnailPresentationLoader>(),
            new MediaOperationCoordinator(),
            pageRefresh: pageRefresh,
            audioPlayer: audioPlayer,
            pagedLibrary: paged);
    }

    private static LibraryAssetDto ArchivedAsset(int ordinal) =>
        new(
            Guid.Parse($"00000000-0000-0000-0000-{ordinal:D12}"),
            $"archived-{ordinal:D3}.png",
            $"Archived {ordinal:D3}",
            MediaKind.Image,
            DateTimeOffset.UnixEpoch,
            RelativePath: $"archived-{ordinal:D3}.png",
            LifecycleVersion: 2,
            LifecycleState: LibraryLifecycleState.Archived);

    private static MediaAssetRow ArchivedRow(
        Guid id,
        string filename,
        int ordinal) =>
        new()
        {
            Id = id,
            MediaKind = MediaKind.Image,
            ActualFilename = filename,
            DisplayName = $"Archived {ordinal:D3}",
            RelativePath = filename,
            NormalizedRelativePath = filename.ToUpperInvariant(),
            Size = 1,
            Sha256 = new string('A', 64),
            MetadataVersion = 1,
            LifecycleState = LibraryLifecycleState.Archived,
            LifecycleVersion = 2,
            CreatedAtUtc = DateTimeOffset.UnixEpoch,
            UpdatedAtUtc = DateTimeOffset.UnixEpoch
        };

    private static MediaAssetRow ActiveImageRow(
        Guid id,
        string filename,
        int ordinal) =>
        ActiveMediaRow(
            id,
            filename,
            MediaKind.Image,
            ordinal,
            DateTimeOffset.UnixEpoch);

    private static MediaAssetRow ActiveMediaRow(
        Guid id,
        string filename,
        MediaKind kind,
        int ordinal,
        DateTimeOffset createdAtUtc) =>
        new()
        {
            Id = id,
            MediaKind = kind,
            ActualFilename = filename,
            DisplayName = $"Active image {ordinal:D3}",
            RelativePath = filename,
            NormalizedRelativePath = filename.ToUpperInvariant(),
            Size = 1,
            Sha256 = new string('B', 64),
            MetadataVersion = 1,
            LifecycleState = LibraryLifecycleState.Active,
            LifecycleVersion = 1,
            CreatedAtUtc = createdAtUtc,
            UpdatedAtUtc = DateTimeOffset.UnixEpoch
        };

    private static LibraryAssetDto ActiveImageAsset(int ordinal) =>
        ActiveMediaAsset(ordinal, MediaKind.Image, $"active-image-{ordinal:D3}.png");

    private static LibraryAssetDto ActiveEBookAsset(
        int ordinal,
        string identityLabel) =>
        ActiveMediaAsset(
            ordinal,
            MediaKind.EBook,
            $"ebook-{identityLabel}-{ordinal:D3}.epub") with
        {
            DisplayName = "Same EBook"
        };

    private static LibraryAssetDto ActiveMediaAsset(
        int ordinal,
        MediaKind kind,
        string filename) =>
        new(
            Guid.Parse($"00000000-0000-0000-0000-{ordinal:D12}"),
            filename,
            $"Active {ordinal:D3}",
            kind,
            DateTimeOffset.UnixEpoch,
            RelativePath: filename,
            LifecycleVersion: 1,
            LifecycleState: LibraryLifecycleState.Active);

    private static string RepositoryRoot()
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(
                   root,
                   "apps",
                   "media-desktop",
                   "Directory.Packages.props")))
        {
            root = Directory.GetParent(root)?.FullName
                ?? throw new DirectoryNotFoundException(
                    "Repository root was not found.");
        }
        return root;
    }

    private static T Stub<T>(
        Func<MethodInfo, object?[]?, object?>? handler = null)
        where T : class
    {
        T proxy = DispatchProxy.Create<T, DispatchStub<T>>();
        ((DispatchStub<T>)(object)proxy).Handler =
            handler ?? ((method, _) => DefaultProxyResult(method));
        return proxy;
    }

    private static object? DefaultProxyResult(MethodInfo method)
    {
        Type returnType = method.ReturnType;
        if (returnType == typeof(void))
            return null;
        if (returnType == typeof(Task))
            return Task.CompletedTask;
        if (returnType.IsGenericType
            && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            Type resultType = returnType.GetGenericArguments()[0];
            object? result = resultType.IsValueType
                ? Activator.CreateInstance(resultType)
                : null;
            return typeof(Task)
                .GetMethod(nameof(Task.FromResult))!
                .MakeGenericMethod(resultType)
                .Invoke(null, [result]);
        }
        if (returnType.IsValueType)
            return Activator.CreateInstance(returnType);
        return null;
    }

    public class DispatchStub<T> : DispatchProxy
        where T : class
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } =
            static (_, _) => null;

        protected override object? Invoke(
            MethodInfo? targetMethod,
            object?[]? args) =>
            targetMethod is null
                ? null
                : Handler(targetMethod, args);
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Enqueue(Action callback) => callback();
    }

    private sealed class ImmediateDebounceScheduler : IDebounceScheduler
    {
        public Task DelayAsync(
            TimeSpan delay,
            CancellationToken cancellationToken)
        {
            _ = delay;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class ManualPageRefreshLoop : IPageRefreshLoop
    {
        private Func<CancellationToken, Task>? _refreshAsync;

        public void Start(Func<CancellationToken, Task> refreshAsync)
        {
            _refreshAsync = refreshAsync;
        }

        public Task StopAsync()
        {
            _refreshAsync = null;
            return Task.CompletedTask;
        }

        public Task RunOnceAsync(CancellationToken cancellationToken)
        {
            Func<CancellationToken, Task> refresh =
                _refreshAsync
                ?? throw new InvalidOperationException(
                    "Automatic refresh was not started.");
            return refresh(cancellationToken);
        }
    }

    private sealed class EmptyTaxonomySearchService : ITaxonomySearchService
    {
        public Task<IReadOnlyList<TaxonomyTermDto>> SearchAsync(
            TaxonomyKind kind,
            string? query,
            CancellationToken cancellationToken)
        {
            _ = kind;
            _ = query;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<TaxonomyTermDto>>([]);
        }
    }

    private sealed class EmptyMissingRecordService
        : ILibraryMissingRecordService
    {
        public Task<LibraryMissingRecordListDto> SearchAsync(
            LibraryMissingRecordQuery query,
            CancellationToken cancellationToken)
        {
            _ = query;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(
                new LibraryMissingRecordListDto(null, 0, []));
        }

        public Task<LibraryRemoveMissingResult> RemoveAsync(
            LibraryRemoveMissingRequest request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class FixedSortPreferenceService
        : ILibrarySortPreferenceService
    {
        public Task<LibrarySortPreference> LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(LibrarySortPreference.Default);
        }

        public Task<string?> SaveAsync(
            LibrarySortPreference preference,
            CancellationToken cancellationToken)
        {
            _ = preference;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<string?>(null);
        }
    }

    private sealed class FixedSettingsStore(
        string? libraryDirectory = null) : IDirectorySettingsStore
    {
        public Task<LibraryFolders?> LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<LibraryFolders?>(
                libraryDirectory is null
                    ? null
                    : new(
                        Path.Combine(libraryDirectory, "inbox"),
                        libraryDirectory,
                        Path.Combine(libraryDirectory, "work")));
        }

        public Task SaveAsync(
            LibraryFolders value,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class FixedAvailabilityProbe(
        IReadOnlyDictionary<string, LibraryAssetAvailability>? states = null)
        : ILibraryAvailabilityProbe
    {
        private readonly IReadOnlyDictionary<string, LibraryAssetAvailability>
            _states = states
                ?? new Dictionary<string, LibraryAssetAvailability>();

        public ValueTask<IReadOnlyList<LibraryAssetAvailability>>
            ProbeAsync(
                string libraryDirectory,
                IReadOnlyList<string> relativePaths,
                CancellationToken cancellationToken) =>
            ValueTask.FromResult<
                IReadOnlyList<LibraryAssetAvailability>>(
                relativePaths
                    .Select(_ => LibraryAssetAvailability.Unknown)
                    .ToArray());

        public ValueTask<IReadOnlyList<LibraryAssetAvailability>>
            ProbeStorageRootAsync(
                string rootDirectory,
                LibraryStorageRoot root,
                IReadOnlyList<LibraryAvailabilityEntry> entries,
                CancellationToken cancellationToken) =>
            ValueTask.FromResult<
                IReadOnlyList<LibraryAssetAvailability>>(
                entries
                    .Select(entry =>
                        _states.GetValueOrDefault(
                            entry.RelativePath,
                            LibraryAssetAvailability.Unknown))
                    .ToArray());
    }

    private sealed class DelayedSecondPageService(LibraryAssetDto first)
        : ILibraryPagedQueryService
    {
        public TaskCompletionSource SecondPageStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string ReadScopeId { get; } =
            Guid.NewGuid().ToString("N");

        public async Task<LibraryPageResult> SearchAsync(
            LibraryPageRequest request,
            CancellationToken cancellationToken)
        {
            if (request.Cursor is null)
            {
                return new(
                    LibraryPageResultStatus.Success,
                    [first],
                    true,
                    new LibraryPageCursor(1, "digest", ReadScopeId),
                    null);
            }

            SecondPageStarted.TrySetResult();
            await _release.Task.WaitAsync(cancellationToken);
            LibraryAssetDto second = ArchivedAsset(99);
            return new(
                LibraryPageResultStatus.Success,
                [second],
                false,
                null,
                null);
        }

        public void ReleaseSecondPage() => _release.TrySetResult();
    }

    private sealed class FixedAudioBatchPagedService(
        IReadOnlyList<LibraryAssetDto> first,
        IReadOnlyList<LibraryAssetDto> second)
        : ILibraryPagedQueryService
    {
        public int CallCount { get; private set; }
        public string ReadScopeId { get; } =
            Guid.NewGuid().ToString("N");

        public Task<LibraryPageResult> SearchAsync(
            LibraryPageRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.Query.LifecycleState
                    != LibraryLifecycleState.Active
                || request.Query.Media != LibraryMediaFilter.Audio)
            {
                throw new InvalidOperationException(
                    "The Active audio fixture received another query.");
            }
            CallCount++;
            if (request.Cursor is null)
            {
                return Task.FromResult(new LibraryPageResult(
                    LibraryPageResultStatus.Success,
                    first,
                    true,
                    new LibraryPageCursor(
                        first.Count,
                        "digest",
                        ReadScopeId),
                    null));
            }
            if (request.Cursor.Offset != first.Count)
            {
                throw new InvalidOperationException(
                    "Unexpected Active audio page cursor.");
            }
            return Task.FromResult(new LibraryPageResult(
                LibraryPageResultStatus.Success,
                second,
                false,
                null,
                null));
        }
    }

    private sealed class FixedRawPagedActiveEBookService(
        IReadOnlyList<LibraryAssetDto> first,
        IReadOnlyList<LibraryAssetDto> second,
        IReadOnlyList<LibraryAssetDto> third)
        : ILibraryPagedQueryService
    {
        public List<int> RequestedOffsets { get; } = [];

        public string ReadScopeId { get; } =
            Guid.NewGuid().ToString("N");

        public Task<LibraryPageResult> SearchAsync(
            LibraryPageRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.Query.LifecycleState
                    != LibraryLifecycleState.Active
                || request.Query.Media != LibraryMediaFilter.EBook)
            {
                throw new InvalidOperationException(
                    "The Active ebook fixture received another query.");
            }

            int offset = request.Cursor?.Offset ?? 0;
            RequestedOffsets.Add(offset);
            return Task.FromResult(offset switch
            {
                0 => new LibraryPageResult(
                    LibraryPageResultStatus.Success,
                    first,
                    true,
                    new LibraryPageCursor(
                        5,
                        "digest",
                        ReadScopeId),
                    null),
                5 => new LibraryPageResult(
                    LibraryPageResultStatus.Success,
                    second,
                    true,
                    new LibraryPageCursor(
                        9,
                        "digest",
                        ReadScopeId),
                    null),
                9 => new LibraryPageResult(
                    LibraryPageResultStatus.Success,
                    third,
                    false,
                    null,
                    null),
                _ => throw new InvalidOperationException(
                    "Unexpected Active ebook cursor.")
            });
        }
    }

    private sealed class FixedStorageRootProvider(
        string libraryRoot,
        string softwareRoot) : ILibraryStorageRootProvider
    {
        public ValueTask<string?> GetRootDirectoryAsync(
            LibraryStorageRoot root,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<string?>(
                root switch
                {
                    LibraryStorageRoot.Library => libraryRoot,
                    LibraryStorageRoot.Software => softwareRoot,
                    _ => null
                });
        }
    }

    private sealed class CountingLibraryQueryService(
        ILibraryQueryService inner) : ILibraryQueryService
    {
        public int SearchCalls { get; private set; }

        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken)
        {
            SearchCalls++;
            return inner.SearchAsync(query, cancellationToken);
        }

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken) =>
            inner.GetDetailsAsync(assetId, cancellationToken);

        public Task<LibraryMetadataOnlyDetailsDto?>
            GetMetadataOnlyDetailsAsync(
                LibraryMetadataOnlyDetailsRequest request,
                CancellationToken cancellationToken) =>
            inner.GetMetadataOnlyDetailsAsync(
                request,
                cancellationToken);
    }

    private sealed class UnavailableVideoPreviewResolver
        : IMediaPreviewResolver
    {
        public Task<PreviewDescriptor> ResolveAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new PreviewDescriptor(
                MediaKind.Video,
                @"C:\library\preview-unavailable.mp4",
                Exists: false,
                owner.Id,
                "preview-unavailable.mp4"));
        }

        public Task<IPreviewReadLease> ResolveWithReadUseAsync(
            MetadataOwner owner,
            CancellationToken cancellationToken)
        {
            _ = owner;
            _ = cancellationToken;
            return Task.FromException<IPreviewReadLease>(
                new NotSupportedException(
                    "preview.held_read_use_not_supported"));
        }
    }

    private sealed class FixedEBookLibraryQueryService(
        IReadOnlyList<LibraryAssetDto> items) : ILibraryQueryService
    {
        public int FullSearchCalls { get; private set; }

        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FullSearchCalls++;
            return Task.FromResult(items);
        }

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LibraryAssetDto? item = items.SingleOrDefault(
                candidate => candidate.Id == assetId);
            return Task.FromResult<LibraryAssetDetailsDto?>(
                item is null
                    ? null
                    : new LibraryAssetDetailsDto(
                        item,
                        new MetadataDocument(
                            new MetadataOwner(
                                MetadataOwnerKind.MediaAsset,
                                item.Id),
                            item.DisplayName,
                            [],
                            null,
                            [],
                            1),
                        1,
                        new string('C', 64),
                        null));
        }
    }

    private sealed class UnexpectedPagedQueryService
        : ILibraryPagedQueryService
    {
        public int CallCount { get; private set; }

        public string ReadScopeId { get; } =
            Guid.NewGuid().ToString("N");

        public Task<LibraryPageResult> SearchAsync(
            LibraryPageRequest request,
            CancellationToken cancellationToken)
        {
            _ = request;
            _ = cancellationToken;
            CallCount++;
            throw new InvalidOperationException(
                "A restricted Active ebook query must use the full query.");
        }
    }

    private sealed class FixedTwoPageActiveImageService(
        LibraryAssetDto first,
        LibraryAssetDto second) : ILibraryPagedQueryService
    {
        public string ReadScopeId { get; } = Guid.NewGuid().ToString("N");

        public Task<LibraryPageResult> SearchAsync(
            LibraryPageRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.Query.LifecycleState != LibraryLifecycleState.Active
                || request.Query.Media != LibraryMediaFilter.Image)
            {
                throw new InvalidOperationException(
                    "The Active image fixture received another query.");
            }
            return Task.FromResult(
                request.Cursor is null
                    ? new LibraryPageResult(
                        LibraryPageResultStatus.Success,
                        [first],
                        true,
                        new LibraryPageCursor(1, "digest", ReadScopeId),
                        null)
                    : new LibraryPageResult(
                        LibraryPageResultStatus.Success,
                        [second],
                        false,
                        null,
                        null));
        }
    }

    private sealed class FixedDefaultTwoPageService(
        LibraryAssetDto first,
        LibraryAssetDto second) : ILibraryPagedQueryService
    {
        public string ReadScopeId { get; } = Guid.NewGuid().ToString("N");

        public Task<LibraryPageResult> SearchAsync(
            LibraryPageRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.Query.LifecycleState
                    != LibraryLifecycleState.Active
                || request.Query.Media != LibraryMediaFilter.All)
            {
                throw new InvalidOperationException(
                    "The Active default fixture received another query.");
            }
            return Task.FromResult(
                request.Cursor is null
                    ? new LibraryPageResult(
                        LibraryPageResultStatus.Success,
                        [first],
                        true,
                        new LibraryPageCursor(
                            1,
                            "digest",
                            ReadScopeId),
                        null)
                    : new LibraryPageResult(
                        LibraryPageResultStatus.Success,
                        [second],
                        false,
                        null,
                        null));
        }
    }

    private sealed class SinglePageActiveDefaultService(
        LibraryAssetDto item,
        LibraryMediaFilter expectedMedia = LibraryMediaFilter.All)
        : ILibraryPagedQueryService
    {
        public int CallCount { get; private set; }
        public string ReadScopeId { get; } =
            Guid.NewGuid().ToString("N");

        public Task<LibraryPageResult> SearchAsync(
            LibraryPageRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            if (request.Cursor is not null
                || request.Query.LifecycleState
                    != LibraryLifecycleState.Active
                || request.Query.Media != expectedMedia)
            {
                throw new InvalidOperationException(
                    "The Active default fixture received another query.");
            }
            return Task.FromResult(new LibraryPageResult(
                LibraryPageResultStatus.Success,
                [item],
                false,
                null,
                null));
        }
    }

    private sealed class FailingSecondPageActiveDefaultService(
        LibraryAssetDto first) : ILibraryPagedQueryService
    {
        public string ReadScopeId { get; } = Guid.NewGuid().ToString("N");

        public Task<LibraryPageResult> SearchAsync(
            LibraryPageRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.Query.LifecycleState
                    != LibraryLifecycleState.Active
                || request.Query.Media != LibraryMediaFilter.All)
            {
                throw new InvalidOperationException(
                    "The Active default fixture received another query.");
            }
            if (request.Cursor is not null)
            {
                throw new InvalidOperationException(
                    "Synthetic second-page failure.");
            }
            return Task.FromResult(new LibraryPageResult(
                LibraryPageResultStatus.Success,
                [first],
                true,
                new LibraryPageCursor(
                    1,
                    "digest",
                    ReadScopeId),
                null));
        }
    }

    private sealed class SwitchableLibraryQueryService(
        LibraryAssetDto activeTarget) : ILibraryQueryService
    {
        public LibraryQuery? LastQuery { get; private set; }

        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastQuery = query;
            if (query.LifecycleState != LibraryLifecycleState.Active
                || query.Media != LibraryMediaFilter.All)
            {
                throw new InvalidOperationException(
                    "Only the full Active search target query is expected.");
            }
            return Task.FromResult<IReadOnlyList<LibraryAssetDto>>(
                [activeTarget]);
        }

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (assetId != activeTarget.Id)
            {
                return Task.FromResult<LibraryAssetDetailsDto?>(null);
            }
            return Task.FromResult<LibraryAssetDetailsDto?>(
                new LibraryAssetDetailsDto(
                    activeTarget,
                    new MetadataDocument(
                        new MetadataOwner(
                            MetadataOwnerKind.MediaAsset,
                            activeTarget.Id),
                        activeTarget.DisplayName,
                        [],
                        null,
                        [],
                        1),
                    3,
                    new string('C', 64),
                    null));
        }

        public Task<LibraryMetadataOnlyDetailsDto?>
            GetMetadataOnlyDetailsAsync(
                LibraryMetadataOnlyDetailsRequest request,
                CancellationToken cancellationToken) =>
            Task.FromResult<LibraryMetadataOnlyDetailsDto?>(null);
    }

    private sealed class ThrowingLibraryQueryService
        : ILibraryQueryService
    {
        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "Paged lifecycle browse must not consume the full query.");

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken) =>
            Task.FromResult<LibraryAssetDetailsDto?>(null);

        public Task<LibraryMetadataOnlyDetailsDto?>
            GetMetadataOnlyDetailsAsync(
                LibraryMetadataOnlyDetailsRequest request,
                CancellationToken cancellationToken) =>
            Task.FromResult<LibraryMetadataOnlyDetailsDto?>(null);
    }

    private sealed class SingleLibraryQueryService(LibraryAssetDto asset)
        : ILibraryQueryService
    {
        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<LibraryAssetDto>>([asset]);
        }

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken) =>
            Task.FromResult<LibraryAssetDetailsDto?>(null);

        public Task<LibraryMetadataOnlyDetailsDto?>
            GetMetadataOnlyDetailsAsync(
                LibraryMetadataOnlyDetailsRequest request,
                CancellationToken cancellationToken) =>
            Task.FromResult<LibraryMetadataOnlyDetailsDto?>(null);
    }

    private sealed class ThrowIfCalledPagedQueryService
        : ILibraryPagedQueryService
    {
        public int CallCount { get; private set; }
        public string ReadScopeId { get; } =
            Guid.NewGuid().ToString("N");

        public Task<LibraryPageResult> SearchAsync(
            LibraryPageRequest request,
            CancellationToken cancellationToken)
        {
            CallCount++;
            throw new InvalidOperationException(
                "The Active full query must not use the paged store.");
        }
    }

    private sealed class AudioDetailsLibraryQueryService(
        ILibraryQueryService inner,
        Guid audioId,
        LibraryAssetDto? detailedCard = null) : ILibraryQueryService
    {
        public int FullSearchCalls { get; private set; }

        public Task<IReadOnlyList<LibraryAssetDto>> SearchAsync(
            LibraryQuery query,
            CancellationToken cancellationToken)
        {
            FullSearchCalls++;
            return inner.SearchAsync(query, cancellationToken);
        }

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken) =>
            assetId == audioId
                ? Task.FromResult<LibraryAssetDetailsDto?>(
                    new LibraryAssetDetailsDto(
                        detailedCard ?? new LibraryAssetDto(
                            audioId,
                            "first-page.mp3",
                            "First-page track",
                            MediaKind.Audio,
                            DateTimeOffset.UnixEpoch.AddMinutes(100),
                            MetadataVersion: 1,
                            RelativePath: "first-page.mp3",
                            LifecycleVersion: 1,
                            LifecycleState: LibraryLifecycleState.Active),
                        new MetadataDocument(
                            new MetadataOwner(
                                MetadataOwnerKind.MediaAsset,
                                audioId),
                            "First-page track",
                            [],
                            null,
                            [],
                            1),
                        8,
                        new string('A', 64)))
                : inner.GetDetailsAsync(assetId, cancellationToken);

        public Task<LibraryMetadataOnlyDetailsDto?>
            GetMetadataOnlyDetailsAsync(
                LibraryMetadataOnlyDetailsRequest request,
                CancellationToken cancellationToken) =>
            inner.GetMetadataOnlyDetailsAsync(
                request,
                cancellationToken);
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

    private sealed class FakeAudioSourceAccess : IAudioSourceAccess
    {
        private static readonly AudioSpaceBinding SharedBinding =
            new(
                WriterSessionReference.ForLegacy(
                    new LegacyOwnerInstanceId(Guid.NewGuid()),
                    Guid.NewGuid(),
                    Guid.NewGuid()),
                new RootIdentity(
                    1,
                    "00000000000000000000000000000001"),
                Path.Combine(
                    AppContext.BaseDirectory,
                    "library-paging-audio.db"),
                Path.Combine(
                    AppContext.BaseDirectory,
                    "library-paging-audio"));

        public AudioSpaceBinding Binding => SharedBinding;

        public Task<IAudioSourceLease> OpenAsync(
            AudioAssetReference asset,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IAudioSourceLease>(
                new FakeAudioSourceLease(
                    SharedBinding,
                    new AudioSourceVersion(
                        asset.AssetId,
                        asset.ExpectedMetadataVersion,
                        new string('A', 64),
                        8)));
        }
    }

    private sealed class FakeAudioSourceLease(
        AudioSpaceBinding binding,
        AudioSourceVersion version) : IAudioSourceLease
    {
        public AudioSpaceBinding Binding { get; } = binding;
        public AudioSourceVersion Version { get; } = version;
        public Stream Content { get; } =
            new MemoryStream(new byte[8], writable: false);
        public string? ContentType => "audio/mpeg";
        public ValueTask DisposeAsync() =>
            Content.DisposeAsync();
    }

    private sealed class FakeAudioPlaybackAdapter
        : IAudioPlaybackAdapter
    {
        public event Action<AudioPlaybackObservation>? PlaybackChanged;
        public Guid PlaybackId { get; private set; }
        public int PlayCalls { get; private set; }

        public Task<AudioPlaybackObservation> PrepareAsync(
            Guid playbackId,
            IAudioSourceLease source,
            TimeSpan? resumePosition,
            CancellationToken cancellationToken)
        {
            _ = source;
            cancellationToken.ThrowIfCancellationRequested();
            PlaybackId = playbackId;
            return Task.FromResult(new AudioPlaybackObservation(
                playbackId,
                AudioPlaybackState.Paused,
                resumePosition ?? TimeSpan.Zero,
                TimeSpan.FromMinutes(1)));
        }

        public Task<AudioPlaybackObservation> PlayAsync(
            Guid playbackId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PlaybackId = playbackId;
            PlayCalls++;
            AudioPlaybackObservation observation = new(
                playbackId,
                AudioPlaybackState.Playing,
                TimeSpan.Zero,
                TimeSpan.FromMinutes(1));
            PlaybackChanged?.Invoke(observation);
            return Task.FromResult(observation);
        }

        public Task<AudioPlaybackObservation> PauseAsync(
            Guid playbackId,
            CancellationToken cancellationToken) =>
            Publish(
                playbackId,
                AudioPlaybackState.Paused,
                TimeSpan.Zero,
                cancellationToken);

        public Task<AudioPlaybackObservation> SeekAsync(
            Guid playbackId,
            TimeSpan position,
            CancellationToken cancellationToken) =>
            Publish(
                playbackId,
                AudioPlaybackState.Paused,
                position,
                cancellationToken);

        public Task StopAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private Task<AudioPlaybackObservation> Publish(
            Guid playbackId,
            AudioPlaybackState state,
            TimeSpan position,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AudioPlaybackObservation observation = new(
                playbackId,
                state,
                position,
                TimeSpan.FromMinutes(1));
            PlaybackChanged?.Invoke(observation);
            return Task.FromResult(observation);
        }
    }

    private sealed class Factory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() => new(options);
    }
}
