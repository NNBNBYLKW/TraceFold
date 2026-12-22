using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Ingest;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Storage;
using TraceFold.Media.Domain.Inbox;
using TraceFold.Media.Domain.Ingest;
using TraceFold.Media.Domain.Metadata;
using TraceFold.Media.Infrastructure.Persistence;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class AudioTitleIngestPersistenceSQLiteTests
{
    private static readonly DateTimeOffset Instant =
        DateTimeOffset.Parse("2026-12-12T00:00:00Z");

    [Fact]
    public async Task Production_ingest_commit_persists_known_embedded_title()
    {
        await using var connection = new SqliteConnection(
            "Data Source=:memory:");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        var factory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(connection)
                .Options);
        await using (MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(
                TestContext.Current.CancellationToken))
        {
            await context.Database.MigrateAsync(
                TestContext.Current.CancellationToken);
        }
        Guid itemId = await SeedReadyAudioInboxAsync(
            factory,
            TestContext.Current.CancellationToken);
        var store = new EfIngestStore(factory);
        IngestCandidate candidate =
            Assert.IsType<IngestCandidate>(
                await store.LoadCandidateAsync(
                    itemId,
                    TestContext.Current.CancellationToken));
        string hash = new('A', 64);
        IngestOperationRecord operation = await store.CreateAsync(
            new IngestPreparation(
                candidate.InboxItemId,
                candidate.MediaKind,
                candidate.Sources[0].FullPath,
                candidate.Sources[0].Size,
                candidate.Sources[0].LastWriteTimeUtc,
                hash,
                candidate.ActualFilename,
                candidate.Metadata.DisplayName,
                candidate.Metadata.AuthorIds,
                candidate.Metadata.SeriesId,
                candidate.Metadata.TagIds,
                candidate.MetadataVersion),
            IngestExecutionPlan.Create(candidate.ActualFilename),
            TestContext.Current.CancellationToken);
        var committed = new CommittedFile(
            "C:/library/" + candidate.ActualFilename,
            candidate.ActualFilename,
            3,
            hash);
        await store.MarkStagedAsync(
            operation.Id,
            new StagedFile("C:/work/payload", 3, hash),
            TestContext.Current.CancellationToken);
        await store.MarkFileCommittedAsync(
            operation.Id,
            committed,
            TestContext.Current.CancellationToken);
        var metadata = new AudioTechnicalMetadata(
            null,
            null,
            new AudioTagMetadata(
                "Quiet Artist",
                AudioMetadataOrigin.FfprobeStreamTags),
            null,
            null,
            null,
            TimeSpan.FromSeconds(1),
            88_200,
            "pcm_s16le",
            44_100,
            1,
            new AudioTagMetadata(
                "Lantern Song",
                AudioMetadataOrigin.FfprobeFormatTags));

        Guid assetId = await store.CommitAssetWithAudioMetadataAsync(
            operation.Id,
            committed,
            metadata,
            TestContext.Current.CancellationToken);

        AudioTechnicalMetadata? loaded =
            await new EfAudioMetadataStore(factory).LoadAsync(
                assetId,
                TestContext.Current.CancellationToken);
        Assert.NotNull(loaded);
        Assert.Equal("Lantern Song", loaded.Title?.Value);
        Assert.Equal(
            AudioMetadataOrigin.FfprobeFormatTags,
            loaded.Title?.Origin);
    }

    [Fact]
    public async Task Registered_audio_replacement_overwrites_old_title_and_keeps_user_metadata()
    {
        await using var connection = new SqliteConnection(
            "Data Source=:memory:");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        var factory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(connection)
                .Options);
        await using (MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(
                TestContext.Current.CancellationToken))
        {
            await context.Database.MigrateAsync(
                TestContext.Current.CancellationToken);
        }

        RegisteredAudioReplacement replacement =
            await SeedRegisteredAudioReplacementAsync(
                factory,
                TestContext.Current.CancellationToken);
        Guid assetId = await new EfIngestStore(factory)
            .CommitAssetWithAudioMetadataAsync(
                replacement.Operation.Id,
                replacement.Committed,
                Metadata(
                    "Replacement title",
                    AudioMetadataOrigin.FfprobeStreamTags),
                TestContext.Current.CancellationToken);

        Assert.Equal(replacement.AssetId, assetId);
        AudioTechnicalMetadata? loaded =
            await new EfAudioMetadataStore(factory).LoadAsync(
                assetId,
                TestContext.Current.CancellationToken);
        Assert.NotNull(loaded);
        Assert.Equal("Replacement title", loaded.Title?.Value);
        Assert.Equal(
            AudioMetadataOrigin.FfprobeStreamTags,
            loaded.Title?.Origin);
        Assert.Equal("Replacement Artist", loaded.Artist?.Value);
        Assert.Equal("Replacement Album", loaded.Album?.Value);
        await AssertUserMetadataAsync(
            factory,
            assetId,
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Registered_audio_replacement_without_probe_clears_old_technical_metadata()
    {
        await using var connection = new SqliteConnection(
            "Data Source=:memory:");
        await connection.OpenAsync(
            TestContext.Current.CancellationToken);
        var factory = new Factory(
            new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(connection)
                .Options);
        await using (MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(
                TestContext.Current.CancellationToken))
        {
            await context.Database.MigrateAsync(
                TestContext.Current.CancellationToken);
        }

        RegisteredAudioReplacement replacement =
            await SeedRegisteredAudioReplacementAsync(
                factory,
                TestContext.Current.CancellationToken);
        Guid assetId = await new EfIngestStore(factory)
            .CommitAssetWithAudioMetadataAsync(
                replacement.Operation.Id,
                replacement.Committed,
                audioMetadata: null,
                TestContext.Current.CancellationToken);

        Assert.Equal(replacement.AssetId, assetId);
        Assert.Null(
            await new EfAudioMetadataStore(factory).LoadAsync(
                assetId,
                TestContext.Current.CancellationToken));
        await AssertUserMetadataAsync(
            factory,
            assetId,
            TestContext.Current.CancellationToken);
    }

    private static async Task<RegisteredAudioReplacement>
        SeedRegisteredAudioReplacementAsync(
            IDbContextFactory<MediaDesktopDbContext> factory,
            CancellationToken cancellationToken)
    {
        Guid itemId = await SeedReadyAudioInboxAsync(
            factory,
            cancellationToken);
        var store = new EfIngestStore(factory);
        IngestCandidate initialCandidate =
            Assert.IsType<IngestCandidate>(
                await store.LoadCandidateAsync(
                    itemId,
                    cancellationToken));
        Guid assetId = Guid.NewGuid();
        string oldHash = new('B', 64);
        string newHash = new('A', 64);
        DateTimeOffset now = DateTimeOffset.Parse(
            "2026-12-12T00:00:00Z");
        await using (MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(cancellationToken))
        {
            var asset = new MediaAssetRow
            {
                Id = assetId,
                MediaKind = MediaKind.Audio,
                ActualFilename = initialCandidate.ActualFilename,
                RelativePath = initialCandidate.ActualFilename,
                NormalizedRelativePath =
                    initialCandidate.ActualFilename.ToUpperInvariant(),
                DisplayName = "Old Display",
                Size = 3,
                Sha256 = oldHash,
                MetadataVersion = 1,
                LifecycleState = LibraryLifecycleState.Active,
                LifecycleVersion = 1,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            context.MediaAssets.Add(asset);
            context.AudioMetadata.Add(
                new AudioMetadataRow
                {
                    MediaAssetId = assetId,
                    MediaAsset = asset,
                    Album = "Old Album",
                    AlbumOrigin =
                        AudioMetadataOrigin.FfprobeFormatTags,
                    AlbumArtist = "Old Band",
                    AlbumArtistOrigin =
                        AudioMetadataOrigin.FfprobeStreamTags,
                    Artist = "Old Artist",
                    ArtistOrigin =
                        AudioMetadataOrigin.FfprobeStreamTags,
                    TrackOrigin = AudioMetadataOrigin.Unknown,
                    DiscOrigin = AudioMetadataOrigin.Unknown,
                    YearOrigin = AudioMetadataOrigin.Unknown,
                    Title = "Old title",
                    TitleOrigin =
                        AudioMetadataOrigin.FfprobeFormatTags,
                    UpdatedAtUtc = now
                });
            await context.SaveChangesAsync(cancellationToken);
        }

        var cases = new EfConflictCaseStore(
            factory,
            TimeProvider.System);
        Guid matchId = Guid.NewGuid();
        var match = new ConflictMatchRecord(
            matchId,
            ConflictReason.Name,
            IsRegistered: true,
            assetId,
            AssetMetadataVersion: 1,
            initialCandidate.ActualFilename,
            initialCandidate.ActualFilename,
            DisplayName: "Old Display",
            MediaKind.Audio,
            3,
            now,
            oldHash,
            new ConflictMetadataSnapshot(
                null,
                [],
                null,
                []),
            new ConflictTechnicalMetadata(
                "wav",
                null,
                null,
                null),
            AssetLifecycleVersion: 1);
        ConflictCaseRecord conflict =
            await cases.ReplaceOpenAsync(
                itemId,
                new ConflictInputSnapshot(
                    initialCandidate.Sources[0].FullPath,
                    3,
                    now,
                    newHash,
                    initialCandidate.ActualFilename,
                    initialCandidate.MetadataVersion),
                [match],
                cancellationToken);
        await cases.ChooseAsync(
            conflict.Id,
            ConflictResolution.Replace,
            matchId,
            cancellationToken);

        IngestCandidate candidate =
            Assert.IsType<IngestCandidate>(
                await store.LoadCandidateAsync(
                    itemId,
                    cancellationToken));
        var target = new LibraryFileSnapshot(
            "C:/library/" + candidate.ActualFilename,
            candidate.ActualFilename,
            3,
            now,
            oldHash);
        IngestOperationRecord operation = await store.CreateAsync(
            new IngestPreparation(
                candidate.InboxItemId,
                candidate.MediaKind,
                candidate.Sources[0].FullPath,
                candidate.Sources[0].Size,
                candidate.Sources[0].LastWriteTimeUtc,
                newHash,
                candidate.ActualFilename,
                candidate.Metadata.DisplayName,
                candidate.Metadata.AuthorIds,
                candidate.Metadata.SeriesId,
                candidate.Metadata.TagIds,
                candidate.MetadataVersion),
            IngestExecutionPlan.ReplaceRegistered(
                conflict.Id,
                assetId,
                1,
                1,
                target),
            cancellationToken);
        var committed = new CommittedFile(
            "C:/library/" + candidate.ActualFilename,
            candidate.ActualFilename,
            3,
            newHash);
        await store.MarkStagedAsync(
            operation.Id,
            new StagedFile(
                "C:/work/replacement.wav",
                3,
                newHash),
            cancellationToken);
        await store.MarkBackupCreatedAsync(
            operation.Id,
            new ReplacementBackup(
                $"C:/library/.tracefold/recovery/{operation.Id:N}/original.wav",
                $".tracefold/recovery/{operation.Id:N}/original.wav",
                3,
                oldHash),
            cancellationToken);
        await store.MarkFileCommittedAsync(
            operation.Id,
            committed,
            cancellationToken);
        return new(
            assetId,
            operation,
            committed);
    }

    private static AudioTechnicalMetadata Metadata(
        string title,
        AudioMetadataOrigin titleOrigin) =>
        new(
            new AudioTagMetadata(
                "Replacement Album",
                AudioMetadataOrigin.FfprobeFormatTags),
            null,
            new AudioTagMetadata(
                "Replacement Artist",
                AudioMetadataOrigin.FfprobeStreamTags),
            null,
            null,
            null,
            TimeSpan.FromSeconds(1),
            88_200,
            "pcm_s16le",
            44_100,
            1,
            new AudioTagMetadata(title, titleOrigin));

    private static async Task AssertUserMetadataAsync(
        IDbContextFactory<MediaDesktopDbContext> factory,
        Guid assetId,
        CancellationToken cancellationToken)
    {
        await using MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(cancellationToken);
        MediaAssetRow asset = await context.MediaAssets
            .Include(item => item.Authors)
            .Include(item => item.Tags)
            .SingleAsync(
                item => item.Id == assetId,
                cancellationToken);
        Assert.Equal("Shared Display", asset.DisplayName);
        Assert.Equal(2, asset.MetadataVersion);
        Assert.Single(asset.Authors);
        Assert.Single(asset.Tags);
        Assert.NotNull(asset.SeriesId);
    }

    private sealed record RegisteredAudioReplacement(
        Guid AssetId,
        IngestOperationRecord Operation,
        CommittedFile Committed);

    private static async Task<Guid> SeedReadyAudioInboxAsync(
        IDbContextFactory<MediaDesktopDbContext> factory,
        CancellationToken cancellationToken)
    {
        string filename = Guid.NewGuid().ToString("N") + ".wav";
        string path = "C:/inbox/" + filename;
        var source = new ObservedFile(
            path,
            filename,
            ".wav",
            new FileFingerprint(3, Instant),
            Instant);
        var reconciliation = new ScanReconciliation(
            "C:/inbox",
            Instant,
            [
                new CandidateGroup(
                    "direct_media",
                    path.ToUpperInvariant(),
                    MediaKind.Audio,
                    CandidateDisposition.Direct,
                    [source],
                    null)
            ],
            new HashSet<string>(
                [Path.GetFullPath(path).ToUpperInvariant()],
                StringComparer.OrdinalIgnoreCase));
        var scanStore = new EfInboxScanStore(factory);
        await scanStore.ReconcileAsync(
            reconciliation,
            cancellationToken);
        await scanStore.ReconcileAsync(
            reconciliation with { ObservedAtUtc = Instant.AddSeconds(2) },
            cancellationToken);
        await using MediaDesktopDbContext context =
            await factory.CreateDbContextAsync(cancellationToken);
        Guid itemId = await context.InboxItems
            .Select(item => item.Id)
            .SingleAsync(cancellationToken);
        var taxonomy = new EfTaxonomyStore(factory);
        TaxonomyTermDto author = await taxonomy.CreateOrGetAsync(
            TaxonomyKind.Author,
            TaxonomyName.Create("author"),
            cancellationToken);
        TaxonomyTermDto series = await taxonomy.CreateOrGetAsync(
            TaxonomyKind.Series,
            TaxonomyName.Create("series"),
            cancellationToken);
        TaxonomyTermDto tag = await taxonomy.CreateOrGetAsync(
            TaxonomyKind.Tag,
            TaxonomyName.Create("tag"),
            cancellationToken);
        var metadata = new MetadataEditorService(
            new EfMetadataStore(factory),
            taxonomy);
        await metadata.SaveAsync(
            new MetadataOwner(MetadataOwnerKind.InboxItem, itemId),
            new MetadataUpdate(
                "Shared Display",
                [author.Id],
                series.Id,
                [tag.Id],
                0),
            cancellationToken);
        return itemId;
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
