using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Processing;
using TraceFold.Media.Application.Search;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Infrastructure.MediaTools;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class AudioTitleRealProbeSearchSQLiteTests
{
    [Fact]
    [Trait("Effects", "OwnedNativeFilesystemSqlite")]
    public async Task Real_ffprobe_title_survives_store_and_is_found_only_in_music_tag_scope()
    {
        const string ffmpegVariable = "TRACEFOLD_N18_FFMPEG_ROOT";
        string? root = Environment.GetEnvironmentVariable(
            ffmpegVariable);
        if (string.IsNullOrWhiteSpace(root)
            || !File.Exists(Path.Combine(root, "ffmpeg.exe"))
            || !File.Exists(Path.Combine(root, "ffprobe.exe")))
        {
            Assert.Skip(
                "Set TRACEFOLD_N18_FFMPEG_ROOT to an owned directory "
                + "containing ffmpeg.exe and ffprobe.exe.");
            return;
        }

        string fixtureRoot = Directory
            .CreateTempSubdirectory("tracefold-n18-title-probe-")
            .FullName;
        try
        {
            var tool = new FfmpegMediaTool(
                new BundledMediaToolLocator(
                    new MediaToolOptions(root)));
            string alphaPath = Path.Combine(
                fixtureRoot,
                "alpha.wav");
            string betaPath = Path.Combine(
                fixtureRoot,
                "beta.wav");
            await GenerateAsync(
                tool,
                alphaPath,
                330,
                "Other Beacon",
                TestContext.Current.CancellationToken);
            await GenerateAsync(
                tool,
                betaPath,
                523,
                "Lantern Song",
                TestContext.Current.CancellationToken);
            MediaProbeResult alphaProbe = await tool.ProbeAsync(
                alphaPath,
                TestContext.Current.CancellationToken);
            MediaProbeResult betaProbe = await tool.ProbeAsync(
                betaPath,
                TestContext.Current.CancellationToken);
            AudioTechnicalMetadata alpha =
                Assert.IsType<AudioTechnicalMetadata>(
                    alphaProbe.AudioMetadata);
            AudioTechnicalMetadata beta =
                Assert.IsType<AudioTechnicalMetadata>(
                    betaProbe.AudioMetadata);
            Assert.Equal("Other Beacon", alpha.Title?.Value);
            Assert.Equal("Lantern Song", beta.Title?.Value);
            Assert.True(
                beta.Title?.Origin is
                    AudioMetadataOrigin.FfprobeStreamTags
                    or AudioMetadataOrigin.FfprobeFormatTags);
            Assert.Equal("Quiet Artist", beta.Artist?.Value);
            Assert.Equal("City", beta.Album?.Value);
            Assert.DoesNotContain(
                "Lantern Song",
                beta.AlbumArtist?.Value ?? string.Empty,
                StringComparison.Ordinal);

            await using var connection = new SqliteConnection(
                "Data Source=:memory:");
            await connection.OpenAsync(
                TestContext.Current.CancellationToken);
            var factory = new Factory(
                new DbContextOptionsBuilder<MediaDesktopDbContext>()
                    .UseSqlite(connection)
                    .Options);
            Guid alphaId = Guid.NewGuid();
            Guid betaId = Guid.NewGuid();
            await using (MediaDesktopDbContext context =
                await factory.CreateDbContextAsync(
                    TestContext.Current.CancellationToken))
            {
                await context.Database.MigrateAsync(
                    TestContext.Current.CancellationToken);
                context.MediaAssets.AddRange(
                    Asset(alphaId, "alpha.wav"),
                    Asset(betaId, "beta.wav"));
                await context.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
            }

            var store = new EfAudioMetadataStore(factory);
            Assert.Equal(
                AudioMetadataSaveStatus.Saved,
                await store.SaveAsync(
                    alphaId,
                    1,
                    alpha,
                    TestContext.Current.CancellationToken));
            Assert.Equal(
                AudioMetadataSaveStatus.Saved,
                await store.SaveAsync(
                    betaId,
                    1,
                    beta,
                    TestContext.Current.CancellationToken));

            Assert.Equal(
                "Lantern Song",
                (await store.LoadAsync(
                    betaId,
                    TestContext.Current.CancellationToken))
                ?.Title?.Value);
            var library = new LibraryQueryService(
                new EfLibraryQueryStore(factory),
                new SearchSettings(),
                new AvailableProbe());
            LibraryQuery names = SearchQuery(
                LibrarySearchScope.Names);
            LibraryQuery tags = SearchQuery(
                LibrarySearchScope.NamesAndMusicTags);
            IReadOnlyList<LibraryAssetDto> nameRows =
                await library.SearchAsync(
                    names,
                    TestContext.Current.CancellationToken);
            IReadOnlyList<LibraryAssetDto> tagRows =
                await library.SearchAsync(
                    tags,
                    TestContext.Current.CancellationToken);
            Assert.Empty(nameRows);
            LibraryAssetDto only = Assert.Single(tagRows);
            Assert.Equal(betaId, only.Id);
            Assert.Equal("Shared Display", only.DisplayName);
            Assert.Equal("beta.wav", only.ActualFilename);
            Assert.Equal(
                "Lantern Song",
                only.AudioMetadata?.Title?.Value);

            var dependencies =
                new EmptyUnifiedSearchDependencies();
            var search = new UnifiedSearchService(
                library,
                dependencies,
                dependencies);
            UnifiedSearchResult defaultResult =
                await search.SubmitAsync(
                    "Lantern Song",
                    TestContext.Current.CancellationToken);
            UnifiedSearchResult scopedResult =
                await search.SubmitScopedAsync(
                    new UnifiedSearchRequest(
                        "Lantern Song",
                        LibrarySearchScope.NamesAndMusicTags),
                    TestContext.Current.CancellationToken);
            Assert.Empty(
                defaultResult
                    .Group(UnifiedSearchGroupKind.Library)
                    .Items);
            UnifiedSearchItem hit = Assert.Single(
                scopedResult
                    .Group(UnifiedSearchGroupKind.Library)
                    .Items);
            Assert.Equal(betaId, hit.Id);
            Assert.Equal("Lantern Song", hit.MusicTitle);
            Assert.Equal("Shared Display", hit.DisplayName);
            Assert.Equal("beta.wav", hit.ActualFilename);
        }
        finally
        {
            Directory.Delete(fixtureRoot, recursive: true);
        }
    }

    private static async Task GenerateAsync(
        FfmpegMediaTool tool,
        string outputPath,
        int frequency,
        string title,
        CancellationToken cancellationToken)
    {
        TimeSpan duration = TimeSpan.FromSeconds(1);
        string[] arguments =
        [
            "-hide_banner",
            "-loglevel", "error",
            "-y",
            "-f", "lavfi",
            "-i", $"sine=frequency={frequency}:duration=1",
            "-ac", "1",
            "-ar", "44100",
            "-c:a", "pcm_s16le",
            "-metadata", $"title={title}",
            "-metadata", "artist=Quiet Artist",
            "-metadata", "album=City",
            "-metadata", "album_artist=Quiet Band"
        ];
        FfmpegResult result = await tool.RunFfmpegAsync(
            new FfmpegRequest(
                arguments,
                outputPath,
                duration),
            new Progress<int>(_ => { }),
            cancellationToken);
        Assert.Equal(0, result.ExitCode);
    }

    private static LibraryQuery SearchQuery(
        LibrarySearchScope scope) =>
        LibraryQuery.Create(
            "Lantern Song",
            LibraryMediaFilter.Audio,
            [],
            null,
            [],
            false,
            false,
            false,
            LibraryDisplayNameFilter.All,
            LibrarySortField.DisplayName,
            LibrarySortDirection.Ascending,
            searchScope: scope);

    private static MediaAssetRow Asset(
        Guid id,
        string filename)
    {
        DateTimeOffset now = DateTimeOffset.Parse(
            "2026-12-12T00:00:00Z");
        return new()
        {
            Id = id,
            MediaKind = MediaKind.Audio,
            ActualFilename = filename,
            RelativePath = filename,
            NormalizedRelativePath = filename.ToUpperInvariant(),
            DisplayName = "Shared Display",
            Size = 64,
            Sha256 = new string('A', 64),
            MetadataVersion = 1,
            LifecycleState = LibraryLifecycleState.Active,
            LifecycleVersion = 1,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
    }

    private sealed class SearchSettings : IDirectorySettingsStore
    {
        public Task<LibraryFolders?> LoadAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult<LibraryFolders?>(new(
                @"T:\not-created-inbox",
                @"T:\not-created-library",
                @"T:\not-created-work"));

        public Task SaveAsync(
            LibraryFolders folders,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class AvailableProbe : ILibraryAvailabilityProbe
    {
        public ValueTask<IReadOnlyList<LibraryAssetAvailability>>
            ProbeAsync(
                string root,
                IReadOnlyList<string> paths,
                CancellationToken cancellationToken) =>
            ValueTask.FromResult<
                IReadOnlyList<LibraryAssetAvailability>>(
                paths.Select(_ => LibraryAssetAvailability.Available)
                    .ToArray());
    }

    private sealed class EmptyUnifiedSearchDependencies
        : IInboxQueryService,
          ITaxonomySearchService
    {
        public Task<IReadOnlyList<InboxCardDto>> SearchAsync(
            InboxQuery query,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InboxCardDto>>([]);

        public Task<InboxDetailsDto?> GetDetailsAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task ClearMissingAsync(
            Guid inboxItemId,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<TaxonomyTermDto>> SearchAsync(
            TaxonomyKind kind,
            string? query,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TaxonomyTermDto>>([]);
    }

    private sealed class Factory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() =>
            new(options);

        public Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
