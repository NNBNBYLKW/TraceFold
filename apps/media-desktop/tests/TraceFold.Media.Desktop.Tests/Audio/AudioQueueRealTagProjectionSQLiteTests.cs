using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Audio;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Desktop.Audio;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Audio;

public sealed class AudioQueueRealTagProjectionSQLiteTests
{
    [Fact]
    [Trait("Effects", "OwnedNativeFilesystemSqlite")]
    public async Task Queue_metadata_projects_existing_positive_duration_ticks()
    {
        CancellationToken token =
            TestContext.Current.CancellationToken;
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-n28-duration-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string databasePath = Path.Combine(
                root,
                "media-desktop.db");
            var factory = new SqliteContextFactory(databasePath);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                await context.Database.MigrateAsync(token);
                Guid assetId = Guid.Parse(
                    "84000000-0000-4000-8000-000000000001");
                DateTimeOffset now =
                    new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
                MediaAssetRow asset = new()
                {
                    Id = assetId,
                    ActualFilename = "N28-Duration.wav",
                    DisplayName = "N28 Duration",
                    MediaKind = MediaKind.Audio,
                    RelativePath = "N28-Duration.wav",
                    NormalizedRelativePath =
                        "N28-DURATION.WAV",
                    Size = 2048,
                    Sha256 = new string('D', 64),
                    MetadataVersion = 1,
                    LifecycleState =
                        LibraryLifecycleState.Active,
                    LifecycleVersion = 1,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                    StorageRoot = LibraryStorageRoot.Library
                };
                context.MediaAssets.Add(asset);
                context.AudioMetadata.Add(new AudioMetadataRow
                {
                    MediaAssetId = assetId,
                    MediaAsset = asset,
                    Album = null,
                    AlbumOrigin = AudioMetadataOrigin.Unknown,
                    AlbumArtist = null,
                    AlbumArtistOrigin =
                        AudioMetadataOrigin.Unknown,
                    Artist = null,
                    ArtistOrigin = AudioMetadataOrigin.Unknown,
                    Track = null,
                    TrackOrigin = AudioMetadataOrigin.Unknown,
                    Disc = null,
                    DiscOrigin = AudioMetadataOrigin.Unknown,
                    Year = null,
                    YearOrigin = AudioMetadataOrigin.Unknown,
                    DurationTicks =
                        TimeSpan.FromMinutes(2.25).Ticks,
                    Bitrate = null,
                    CodecName = null,
                    SampleRate = null,
                    Channels = null,
                    UpdatedAtUtc = now
                });
                await context.SaveChangesAsync(token);

                var store = new EfLibraryQueryStore(factory);
                IReadOnlyList<LibraryAudioQueueMetadataDto> rows =
                    await store.GetAudioQueueMetadataAsync(
                        [assetId],
                        token);
                LibraryAudioQueueMetadataDto row =
                    Assert.Single(rows);
                Assert.Equal(
                    TimeSpan.FromMinutes(2.25),
                    row.Duration);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    [Trait("Effects", "OwnedNativeFilesystemSqlite")]
    public async Task Full_paged_and_cold_queue_metadata_paths_agree_for_real_sqlite()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string root = Path.Combine(
            Path.GetTempPath(),
            "tracefold-p3b-real-tags-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string databasePath = Path.Combine(root, "media-desktop.db");
            var factory = new SqliteContextFactory(databasePath);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                await context.Database.MigrateAsync(token);
            }

            const int trackCount = 70;
            const int matchingStart = 28;
            const int matchingCount = 36;
            Guid[] assetIds = Enumerable.Range(0, trackCount)
                .Select(index => Guid.Parse(
                    "82000000-0000-4000-8000-" +
                    (index + 1).ToString(
                        "D12",
                        System.Globalization.CultureInfo.InvariantCulture)))
                .ToArray();
            DateTimeOffset now =
                new(2026, 12, 6, 16, 0, 0, TimeSpan.Zero);
            await using (MediaDesktopDbContext context =
                factory.CreateDbContext())
            {
                for (int index = 0; index < trackCount; index++)
                {
                    string fileName =
                        $"Real-Tag-{index + 1:D2}.wav";
                    MediaAssetRow asset = new()
                    {
                        Id = assetIds[index],
                        ActualFilename = fileName,
                        DisplayName = $"定位填充曲 {index + 1}",
                        MediaKind = MediaKind.Audio,
                        RelativePath = fileName,
                        NormalizedRelativePath =
                            fileName.ToUpperInvariant(),
                        Size = 8144,
                        Sha256 = (index + 1).ToString(
                            "X64",
                            System.Globalization.CultureInfo.InvariantCulture),
                        MetadataVersion = 1,
                        LifecycleState =
                            LibraryLifecycleState.Active,
                        LifecycleVersion = 1,
                        CreatedAtUtc = now.AddSeconds(index),
                        UpdatedAtUtc = now.AddSeconds(index),
                        StorageRoot = LibraryStorageRoot.Library
                    };
                    bool matched =
                        index >= matchingStart
                        && index < matchingStart + matchingCount;
                    bool titleOnly = index == matchingStart;
                    string? title = index == matchingStart
                        ? "Lantern Song"
                        : index == matchingStart + 1
                            ? "Other Beacon"
                            : null;
                    AudioMetadataOrigin titleOrigin =
                        title is null
                            ? AudioMetadataOrigin.Unknown
                            : AudioMetadataOrigin.FfprobeFormatTags;
                    context.MediaAssets.Add(asset);
                    context.AudioMetadata.Add(new AudioMetadataRow
                    {
                        MediaAssetId = asset.Id,
                        MediaAsset = asset,
                        Album = matched && !titleOnly
                            ? "Queue Locator Filler"
                            : "Other Album",
                        AlbumOrigin =
                            AudioMetadataOrigin.FfprobeFormatTags,
                        AlbumArtist = matched && !titleOnly
                            ? "TraceFold QA"
                            : "Other Artist",
                        AlbumArtistOrigin =
                            AudioMetadataOrigin.FfprobeFormatTags,
                        Artist = matched && !titleOnly
                            ? "TraceFold QA"
                            : "Other Artist",
                        ArtistOrigin =
                            AudioMetadataOrigin.FfprobeFormatTags,
                        Track = $"{index + 1}/70",
                        TrackOrigin =
                            AudioMetadataOrigin.FfprobeFormatTags,
                        Title = title,
                        TitleOrigin = titleOrigin,
                        Disc = null,
                        DiscOrigin = AudioMetadataOrigin.Unknown,
                        Year = null,
                        YearOrigin = AudioMetadataOrigin.Unknown,
                        DurationTicks = TimeSpan
                            .FromSeconds(61 + index)
                            .Ticks,
                        Bitrate = 260608,
                        CodecName = "pcm_s16le",
                        SampleRate = 16000,
                        Channels = 1,
                        UpdatedAtUtc = now.AddSeconds(index)
                    });
                }

                await context.SaveChangesAsync(token);
            }

            var store = new EfLibraryQueryStore(factory);
            var settings = new TestSettings(root);
            var availability = new AllAvailableProbe();
            var fullQuery = new LibraryQueryService(
                store,
                settings,
                availability);
            var pagedQuery = new LibraryPagedQueryService(
                store,
                settings,
                availability);
            IReadOnlyList<LibraryAssetDto> fullItems =
                await fullQuery.SearchAsync(
                    LibraryQuery.Default,
                    token);
            LibraryPageWalkResult pagedItems =
                await new LibraryPageWalker(pagedQuery).WalkAsync(
                    LibraryQuery.Default,
                    64,
                    token);

            Assert.Equal(trackCount, fullItems.Count);
            Assert.Equal(trackCount, pagedItems.Items.Count);
            Assert.Equal(
                fullItems.Select(item => item.Id),
                pagedItems.Items.Select(item => item.Id));
            Assert.Equal([64, 6], pagedItems.PageSizes);
            LibraryAssetDto pagedTitle = pagedItems.Items.Single(
                item => item.Id == assetIds[matchingStart]);
            Assert.Equal(
                "Lantern Song",
                pagedTitle.AudioMetadata?.Title?.Value);
            LibraryAssetDto pagedWithoutTitle = pagedItems.Items.Single(
                item => item.Id == assetIds[matchingStart + 2]);
            Assert.Null(pagedWithoutTitle.AudioMetadata?.Title);

            AudioSpaceBinding binding = Binding(databasePath, root);
            Guid[] entryIds = Enumerable.Range(0, trackCount + 1)
                .Select(index => Guid.Parse(
                    "83000000-0000-4000-8000-" +
                    (index + 1).ToString(
                        "D12",
                        System.Globalization.CultureInfo.InvariantCulture)))
                .ToArray();
            AudioQueueEntry[] entries = assetIds
                .Select((assetId, index) => new AudioQueueEntry(
                    entryIds[index],
                    new AudioAssetReference(assetId, 1)))
                .Append(new AudioQueueEntry(
                    entryIds[trackCount],
                    new AudioAssetReference(assetIds[matchingStart], 1)))
                .ToArray();
            AudioPersistentSnapshot snapshot = new(
                2,
                AudioPersistentSpaceKey.FromBinding(binding),
                entries,
                entryIds[0],
                new Dictionary<Guid, AudioSavedProgress>(),
                AudioRepeatMode.Off,
                false,
                entryIds);

            AudioPlayerViewModel fullViewModel =
                await CreateViewModelAsync(
                    binding,
                    new AudioStoredSession(1, snapshot),
                    fullQuery,
                    [fullItems],
                    token);
            AudioPlayerViewModel coldViewModel =
                await CreateViewModelAsync(
                    binding,
                    new AudioStoredSession(1, snapshot),
                    fullQuery,
                    [],
                    token);

            await WaitUntilAsync(
                () => coldViewModel.QueueRows.Count == trackCount + 1
                    && coldViewModel.QueueRows.All(row =>
                        row.QueueMetadataResolved),
                token);
            Assert.Equal(
                "总时长：1:52:54",
                fullViewModel.QueueDurationSummary);
            Assert.Equal(
                fullViewModel.QueueDurationSummary,
                coldViewModel.QueueDurationSummary);
            AudioQueueRow[] pagedDurationRows =
                coldViewModel.QueueRows
                    .Where(row =>
                        row.EntryId == entryIds[matchingStart]
                        || row.EntryId == entryIds[trackCount])
                    .ToArray();
            Assert.Equal(2, pagedDurationRows.Length);
            Assert.All(
                pagedDurationRows,
                row => Assert.Equal("1:29", row.DurationText));

            string[] fullMatches = LocateAllMatches(
                fullViewModel,
                token,
                matchingCount - 1);
            string[] coldMatches = LocateAllMatches(
                coldViewModel,
                token,
                matchingCount - 1);
            Assert.Equal(matchingCount - 1, fullMatches.Length);
            Assert.Equal(fullMatches, coldMatches);
            Assert.Contains(
                entryIds[matchingStart + 1].ToString("D"),
                fullMatches,
                StringComparer.Ordinal);
            Assert.Contains(
                "定位填充曲 33",
                fullViewModel.QueueLocateResults
                    .Select(result => result.Title));

            foreach (AudioPlayerViewModel viewModel in
                     new[] { fullViewModel, coldViewModel })
            {
                viewModel.QueueLocateQuery = "Lantern Song";
                viewModel.SearchQueueLocateCommand.Execute(null);
                AudioQueueLocateResult[] titleResults =
                    viewModel.QueueLocateResults.ToArray();
                Assert.Equal(2, titleResults.Length);
                Assert.Equal(
                    new[] { entryIds[matchingStart], entryIds[trackCount] },
                    titleResults.Select(result => result.EntryId));
                Assert.True(viewModel.TryResolveQueueLocateTarget(
                    titleResults[0],
                    out AudioQueueRow firstTarget));
                Assert.Equal(
                    entryIds[matchingStart],
                    firstTarget.EntryId);
                Assert.True(viewModel.TryResolveQueueLocateTarget(
                    titleResults[1],
                    out AudioQueueRow secondTarget));
                Assert.Equal(
                    entryIds[trackCount],
                    secondTarget.EntryId);
                Assert.All(
                    titleResults,
                    result =>
                    {
                        Assert.Equal("定位填充曲 29", result.Title);
                        Assert.Contains(
                            "Lantern Song",
                            result.SongTitleText,
                            StringComparison.Ordinal);
                        Assert.Contains(
                            "Lantern Song",
                            result.AccessibleName,
                            StringComparison.Ordinal);
                    });
                AudioQueueRow[] titleRows = viewModel.QueueRows
                    .Where(row =>
                        row.EntryId == entryIds[matchingStart]
                        || row.EntryId == entryIds[trackCount])
                    .ToArray();
                Assert.Equal(2, titleRows.Length);
                Assert.All(
                    titleRows,
                    row =>
                    {
                        Assert.Equal("Lantern Song", row.SongTitle);
                        Assert.Contains(
                            "Lantern Song",
                            row.SongTitleText,
                            StringComparison.Ordinal);
                        Assert.Equal(
                            Microsoft.UI.Xaml.Visibility.Visible,
                            row.SongTitleVisibility);
                    });
                viewModel.ReportQueueLocateResultFocusing(
                    titleResults[1]);
                Assert.Contains(
                    "Lantern Song",
                    viewModel.QueueLocateStatusMessage,
                    StringComparison.Ordinal);

                viewModel.QueueLocateQuery = "Album Lantern";
                viewModel.SearchQueueLocateCommand.Execute(null);
                Assert.Empty(viewModel.QueueLocateResults);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<AudioPlayerViewModel>
        CreateViewModelAsync(
            AudioSpaceBinding binding,
            AudioStoredSession stored,
            ILibraryQueryService query,
            IReadOnlyList<LibraryAssetDto>[] visible,
            CancellationToken token)
    {
        var session = new AudioPlaybackSession(
            new UnusedAccess(binding),
            new UnusedPlayer(),
            new StaticStore(binding, stored));
        var viewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new StaticProvider(session),
            query);
        if (visible.Length != 0)
            viewModel.UpdateLibraryBrowseWindow(visible[0], null);
        await viewModel.InitializeAsync(token);
        if (visible.Length != 0)
            await viewModel.DrainTransportPresentationAsync(token);
        return viewModel;
    }

    private static string[] LocateAllMatches(
        AudioPlayerViewModel viewModel,
        CancellationToken token,
        int expectedCount)
    {
        _ = token;
        viewModel.QueueLocateQuery = "TraceFold QA";
        viewModel.SearchQueueLocateCommand.Execute(null);
        Assert.Equal(20, viewModel.QueueLocateResults.Count);
        Assert.Contains(
            "20/" + expectedCount,
            viewModel.QueueLocateStatusMessage,
            StringComparison.Ordinal);
        viewModel.ShowMoreQueueLocateCommand.Execute(null);
        Assert.Equal(expectedCount, viewModel.QueueLocateResults.Count);
        return viewModel.QueueLocateResults
            .Select(result => result.EntryId.ToString("D"))
            .ToArray();
    }

    private static AudioSpaceBinding Binding(
        string databasePath,
        string libraryRoot) =>
        new(
            WriterSessionReference.ForLegacy(
                new LegacyOwnerInstanceId(Guid.NewGuid()),
                Guid.NewGuid(),
                Guid.NewGuid()),
            new RootIdentity(1, "00000000000000000000000000000001"),
            databasePath,
            libraryRoot);

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        CancellationToken token)
    {
        DateTimeOffset deadline =
            DateTimeOffset.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException(
                    "Queue metadata did not become ready.");
            }
            await Task.Delay(10, token);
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

    private sealed class TestSettings(string root)
        : IDirectorySettingsStore
    {
        private readonly LibraryFolders _folders = new(
            Path.Combine(root, "inbox"),
            Path.Combine(root, "library"),
            Path.Combine(root, "work"));

        public Task<LibraryFolders?> LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<LibraryFolders?>(_folders);
        }

        public Task SaveAsync(
            LibraryFolders folders,
            CancellationToken cancellationToken)
        {
            _ = folders;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }

    private sealed class AllAvailableProbe
        : ILibraryAvailabilityProbe
    {
        public ValueTask<IReadOnlyList<LibraryAssetAvailability>>
            ProbeAsync(
                string root,
                IReadOnlyList<string> paths,
                CancellationToken cancellationToken)
        {
            _ = root;
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<
                IReadOnlyList<LibraryAssetAvailability>>(
                paths.Select(_ => LibraryAssetAvailability.Available)
                    .ToArray());
        }
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Enqueue(Action callback) => callback();
    }

    private sealed class StaticProvider(AudioPlaybackSession session)
        : IAudioLibrarySessionProvider
    {
        public Task<AudioPlaybackSession> GetOrCreateAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(session);
        }
    }

    private sealed class StaticStore(
        AudioSpaceBinding binding,
        AudioStoredSession stored)
        : IAudioQueueProgressStore
    {
        public AudioSpaceBinding Binding { get; } = binding;

        public Task<AudioStoredSession?> LoadAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<AudioStoredSession?>(stored);
        }

        public Task<AudioStateSaveResult> SaveAsync(
            long expectedRevision,
            AudioPersistentSnapshot snapshot,
            CancellationToken cancellationToken)
        {
            _ = snapshot;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new AudioStateSaveResult(
                AudioStateSaveStatus.Saved,
                expectedRevision + 1));
        }
    }

    private sealed class UnusedAccess(AudioSpaceBinding binding)
        : IAudioSourceAccess
    {
        public AudioSpaceBinding Binding { get; } = binding;

        public Task<IAudioSourceLease> OpenAsync(
            AudioAssetReference asset,
            CancellationToken cancellationToken)
        {
            _ = asset;
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException(
                "Queue metadata checks must not open an audio source.");
        }
    }

    private sealed class UnusedPlayer : IAudioPlaybackAdapter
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
                "Queue metadata checks must not prepare playback.");

        public Task<AudioPlaybackObservation> PlayAsync(
            Guid playbackId,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "Queue metadata checks must not play.");

        public Task<AudioPlaybackObservation> PauseAsync(
            Guid playbackId,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "Queue metadata checks must not pause.");

        public Task<AudioPlaybackObservation> SeekAsync(
            Guid playbackId,
            TimeSpan position,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "Queue metadata checks must not seek.");

        public Task StopAsync(CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
