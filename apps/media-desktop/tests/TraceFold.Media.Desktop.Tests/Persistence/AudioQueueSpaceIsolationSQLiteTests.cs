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
using TraceFold.Media.Desktop.Localization;
using TraceFold.Media.Desktop.Services;
using TraceFold.Media.Desktop.Tests.Support;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Audio;

public sealed class AudioQueueSpaceIsolationSQLiteTests
{
    [Fact]
    public async Task Restored_same_name_queue_rows_resolve_only_from_their_own_sqlite_space()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using SqliteConnection firstConnection =
            new("Data Source=:memory:");
        await using SqliteConnection secondConnection =
            new("Data Source=:memory:");
        await firstConnection.OpenAsync(cancellationToken);
        await secondConnection.OpenAsync(cancellationToken);

        Guid firstAssetA = Guid.Parse(
            "10000000-0000-4000-8000-000000000001");
        Guid firstAssetB = Guid.Parse(
            "10000000-0000-4000-8000-000000000002");
        Guid secondAssetA = Guid.Parse(
            "20000000-0000-4000-8000-000000000001");
        Guid secondAssetB = Guid.Parse(
            "20000000-0000-4000-8000-000000000002");
        SpaceFixture first = await SeedSpaceAsync(
            firstConnection,
            "first-audio.db",
            "First Artist",
            [(firstAssetA, 3), (firstAssetB, 4)],
            cancellationToken);
        SpaceFixture second = await SeedSpaceAsync(
            secondConnection,
            "second-audio.db",
            "Second Artist",
            [(secondAssetA, 7), (secondAssetB, 8)],
            cancellationToken);

        Guid firstEntryA = Guid.NewGuid();
        Guid firstEntryB = Guid.NewGuid();
        Guid secondEntryA = Guid.NewGuid();
        Guid secondEntryB = Guid.NewGuid();
        var firstQuery = new RecordingLibraryQueryService(first.Query);
        var secondQuery = new RecordingLibraryQueryService(second.Query);
        AudioPlaybackSession firstSession = Session(
            first.Binding,
            [
                new(
                    firstEntryA,
                    new AudioAssetReference(firstAssetA, 3)),
                new(
                    firstEntryB,
                    new AudioAssetReference(firstAssetB, 4))
            ],
            firstEntryA);
        AudioPlaybackSession secondSession = Session(
            second.Binding,
            [
                new(
                    secondEntryA,
                    new AudioAssetReference(secondAssetA, 7)),
                new(
                    secondEntryB,
                    new AudioAssetReference(secondAssetB, 8))
            ],
            secondEntryA);
        await using AudioPlaybackSession firstSessionLifetime = firstSession;
        await using AudioPlaybackSession secondSessionLifetime = secondSession;
        var firstViewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(firstSession),
            firstQuery);
        var secondViewModel = new AudioPlayerViewModel(
            new ImmediateDispatcher(),
            UiStringTestData.Library(),
            new Provider(secondSession),
            secondQuery);
        firstViewModel.UpdateLibraryBrowseWindow([], null);
        secondViewModel.UpdateLibraryBrowseWindow([], null);

        await firstViewModel.InitializeAsync(cancellationToken);
        await WaitUntilAsync(
            () => firstViewModel.QueueRows.Count == 2
                && firstQuery.CallCount == 1
                && firstViewModel.QueueRows.All(row =>
                    row.Title != UiStringTestData.Library().Get(
                        UiTextKey.AudioUnknownTrack)),
            cancellationToken);
        await secondViewModel.InitializeAsync(cancellationToken);
        await WaitUntilAsync(
            () => secondViewModel.QueueRows.Count == 2
                && secondQuery.CallCount == 1
                && secondViewModel.QueueRows.All(row =>
                    row.Title != UiStringTestData.Library().Get(
                        UiTextKey.AudioUnknownTrack)),
            cancellationToken);

        Assert.Equal(
            [firstEntryA, firstEntryB],
            firstViewModel.QueueRows.Select(row => row.EntryId));
        Assert.Equal(
            [secondEntryA, secondEntryB],
            secondViewModel.QueueRows.Select(row => row.EntryId));
        Assert.Equal("Shared queue title", firstViewModel.CurrentTitle);
        Assert.Equal("Shared queue title", secondViewModel.CurrentTitle);
        Assert.Contains(
            "First Artist",
            firstViewModel.CurrentSubtitle,
            StringComparison.Ordinal);
        Assert.Contains(
            "Second Artist",
            secondViewModel.CurrentSubtitle,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Second Artist",
            firstViewModel.QueueRows.Select(row => row.Subtitle));
        Assert.DoesNotContain(
            "First Artist",
            secondViewModel.QueueRows.Select(row => row.Subtitle));
        Assert.All(
            firstQuery.Requests,
            request => Assert.Equal(
                new[] { firstAssetA, firstAssetB }.Order(),
                request.Order()));
        Assert.All(
            secondQuery.Requests,
            request => Assert.Equal(
                new[] { secondAssetA, secondAssetB }.Order(),
                request.Order()));
        Assert.DoesNotContain(
            firstQuery.Requests.SelectMany(request => request),
            assetId => assetId == secondAssetA || assetId == secondAssetB);
        Assert.DoesNotContain(
            secondQuery.Requests.SelectMany(request => request),
            assetId => assetId == firstAssetA || assetId == firstAssetB);
        Assert.Equal(
            new[] { "Shared queue title", "Later shared title" },
            firstViewModel.QueueRows.Select(row => row.Title));
        Assert.Equal(
            firstViewModel.QueueRows.Select(row => row.Title),
            secondViewModel.QueueRows.Select(row => row.Title));
    }

    private static AudioPlaybackSession Session(
        AudioSpaceBinding binding,
        AudioQueueEntry[] entries,
        Guid currentEntryId)
    {
        var snapshot = new AudioPersistentSnapshot(
            2,
            AudioPersistentSpaceKey.FromBinding(binding),
            entries,
            currentEntryId,
            new Dictionary<Guid, AudioSavedProgress>(),
            AudioRepeatMode.Off,
            false,
            entries.Select(entry => entry.EntryId).ToArray());
        return new AudioPlaybackSession(
            new Access(binding),
            new PlaybackAdapter(),
            new StoredSession(
                binding,
                new AudioStoredSession(1, snapshot)));
    }

    private static async Task<SpaceFixture> SeedSpaceAsync(
        SqliteConnection connection,
        string databaseName,
        string artist,
        IReadOnlyList<(Guid AssetId, long MetadataVersion)> assets,
        CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
            .UseSqlite(connection)
            .Options;
        var factory = new SqliteFactory(options);
        DateTimeOffset created =
            DateTimeOffset.Parse("2026-12-04T00:00:00Z");
        await using (MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(cancellationToken))
        {
            await context.Database.EnsureCreatedAsync(cancellationToken);
            for (int index = 0; index < assets.Count; index++)
            {
                (Guid assetId, long metadataVersion) = assets[index];
                var asset = new MediaAssetRow
                {
                    Id = assetId,
                    MediaKind = MediaKind.Audio,
                    ActualFilename = $"shared-{index + 1}.flac",
                    RelativePath = $"shared-{index + 1}.flac",
                    NormalizedRelativePath =
                        $"SHARED-{index + 1}.FLAC",
                    DisplayName = index == 0
                        ? "Shared queue title"
                        : "Later shared title",
                    Size = 128,
                    Sha256 = new string((char)('A' + index), 64),
                    MetadataVersion = metadataVersion,
                    LifecycleState = LibraryLifecycleState.Active,
                    LifecycleVersion = 1,
                    CreatedAtUtc = created.AddSeconds(index),
                    UpdatedAtUtc = created.AddSeconds(index)
                };
                context.MediaAssets.Add(asset);
                context.AudioMetadata.Add(new AudioMetadataRow
                {
                    MediaAssetId = assetId,
                    MediaAsset = asset,
                    Artist = artist,
                    ArtistOrigin = AudioMetadataOrigin.FfprobeStreamTags,
                    Album = "Shared Album",
                    AlbumOrigin = AudioMetadataOrigin.FfprobeFormatTags,
                    AlbumArtist = artist,
                    AlbumArtistOrigin =
                        AudioMetadataOrigin.FfprobeStreamTags
                });
            }
            await context.SaveChangesAsync(cancellationToken);
        }

        var store = new EfLibraryQueryStore(factory);
        var service = new LibraryQueryService(
            store,
            new NoSettings(),
            new NeverProbe());
        var binding = new AudioSpaceBinding(
            WriterSessionReference.ForLegacy(
                new LegacyOwnerInstanceId(Guid.NewGuid()),
                Guid.NewGuid(),
                Guid.NewGuid()),
            new RootIdentity(
                1,
                "00000000000000000000000000000001"),
            Path.Combine(
                AppContext.BaseDirectory,
                databaseName),
            Path.Combine(
                AppContext.BaseDirectory,
                Path.GetFileNameWithoutExtension(databaseName)));
        return new(binding, service);
    }

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        CancellationToken cancellationToken)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException(
                    "Condition was not reached.");
            }
            await Task.Delay(10, cancellationToken);
        }
    }

    private sealed record SpaceFixture(
        AudioSpaceBinding Binding,
        ILibraryQueryService Query);

    private sealed class RecordingLibraryQueryService(
        ILibraryQueryService inner) : ILibraryQueryService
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
            CancellationToken cancellationToken) =>
            inner.SearchAsync(query, cancellationToken);

        public Task<LibraryAssetDetailsDto?> GetDetailsAsync(
            Guid assetId,
            CancellationToken cancellationToken) =>
            inner.GetDetailsAsync(assetId, cancellationToken);

        public Task<IReadOnlyList<LibraryAudioQueueMetadataDto>>
            GetAudioQueueMetadataAsync(
                IReadOnlyCollection<Guid> assetIds,
                CancellationToken cancellationToken)
        {
            lock (_sync)
            {
                _requests.Add(assetIds.ToArray());
            }
            return inner.GetAudioQueueMetadataAsync(
                assetIds,
                cancellationToken);
        }
    }

    private sealed class NoSettings : IDirectorySettingsStore
    {
        public Task<LibraryFolders?> LoadAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult<LibraryFolders?>(null);

        public Task SaveAsync(
            LibraryFolders folders,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class NeverProbe : ILibraryAvailabilityProbe
    {
        public ValueTask<IReadOnlyList<LibraryAssetAvailability>>
            ProbeAsync(
                string root,
                IReadOnlyList<string> paths,
                CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "Queue labels must not probe media paths.");
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Enqueue(Action callback)
        {
            ArgumentNullException.ThrowIfNull(callback);
            callback();
        }
    }

    private sealed class Access(AudioSpaceBinding binding)
        : IAudioSourceAccess
    {
        public AudioSpaceBinding Binding { get; } = binding;

        public Task<IAudioSourceLease> OpenAsync(
            AudioAssetReference asset,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "Restored queue labels must not open audio.");
    }

    private sealed class StoredSession(
        AudioSpaceBinding binding,
        AudioStoredSession stored) : IAudioQueueProgressStore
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
            CancellationToken cancellationToken) =>
            Task.FromResult(new AudioStateSaveResult(
                AudioStateSaveStatus.Saved,
                expectedRevision + 1));
    }

    private sealed class PlaybackAdapter : IAudioPlaybackAdapter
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
                "Restored queue labels must not prepare audio.");

        public Task<AudioPlaybackObservation> PlayAsync(
            Guid playbackId,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "Restored queue labels must not play audio.");

        public Task<AudioPlaybackObservation> PauseAsync(
            Guid playbackId,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "Restored queue labels must not pause audio.");

        public Task<AudioPlaybackObservation> SeekAsync(
            Guid playbackId,
            TimeSpan position,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException(
                "Restored queue labels must not seek audio.");

        public Task StopAsync(CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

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

    private sealed class SqliteFactory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(options);

        public Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new MediaDesktopDbContext(options));
        }
    }
}
