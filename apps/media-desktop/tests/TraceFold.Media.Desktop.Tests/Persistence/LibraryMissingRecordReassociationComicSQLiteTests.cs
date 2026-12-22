using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Comics;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Comics;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class LibraryMissingRecordReassociationComicSQLiteTests
{
    private static readonly DateTimeOffset SeedTime =
        DateTimeOffset.Parse("2026-12-20T04:00:00Z");

    [Fact]
    public async Task Real_sqlite_comic_reassociation_preserves_volume_state_history_and_reopens()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync(token);
        ComicSeed seed = await fixture.SeedComicAsync(
            Guid.NewGuid(),
            "missing.cbz",
            "restored.CBZ",
            includeTaxonomy: true,
            addVolume: true,
            token);
        EfComicReadingStore readerStore = fixture.CreateComicStore();
        ComicVolumeState initial =
            (await readerStore.LoadAsync(seed.AssetId, token))!;
        Guid[] sourceOrder = initial.SourceManifest.Pages
            .Select(page => page.PageId)
            .ToArray();
        Assert.NotEqual(initial.Manifest.NaturalPageIds, sourceOrder);

        ComicWriteResult ordered = await readerStore.SetOrderAsync(
            seed.AssetId,
            initial.SourceVersionId,
            seed.Sha256,
            initial.OrderVersion,
            ComicOrderKind.Source,
            sourceOrder,
            token);
        Assert.Equal(ComicWriteStatus.Applied, ordered.Status);
        ComicWriteResult progressed = await readerStore.SetProgressAsync(
            seed.AssetId,
            initial.SourceVersionId,
            seed.Sha256,
            ordered.State!.Progress.Version,
            sourceOrder[1],
            0.42,
            false,
            token);
        Assert.Equal(ComicWriteStatus.Applied, progressed.Status);
        Guid bookmarkId = Guid.NewGuid();
        ComicWriteResult bookmarked = await readerStore.SaveBookmarkAsync(
            seed.AssetId,
            initial.SourceVersionId,
            seed.Sha256,
            progressed.State!.HistoryVersion,
            new ComicBookmark(bookmarkId, sourceOrder[2], 0.17, "Keep comic mark"),
            token);
        Assert.Equal(ComicWriteStatus.Applied, bookmarked.Status);

        ComicVolumeState before =
            (await fixture.CreateComicStore().LoadAsync(seed.AssetId, token))!;
        Assert.Equal(ComicVolumeStatus.Active, before.Status);
        Assert.Equal(ComicOrderKind.Source, before.OrderKind);
        Assert.True(before.CanUndo);
        Assert.Equal(0.42, before.Progress.PageOffset);
        Assert.Single(before.Bookmarks, mark => mark.Id == bookmarkId);
        IReadOnlyList<ComicOrderSnapshot> historyBefore =
            await readerStore.LoadHistoryAsync(
                seed.AssetId,
                seed.SourceVersionId,
                token);
        Assert.Equal(2, historyBefore.Count);
        string graphBefore = await fixture.ReadComicGraphAsync(
            seed.AssetId,
            token);

        LibraryMissingRecordComparisonResult comparison =
            await fixture.CompareAsync(seed, seed.CandidateFilename, token);
        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            comparison.Status);
        Assert.True(comparison.ReassociationEligible);
        Assert.Null(comparison.ReassociationErrorCode);

        Guid operationId = Guid.NewGuid();
        LibraryMissingRecordReassociationRequest request =
            fixture.ReassociationRequest(
                seed,
                seed.CandidateFilename,
                comparison.CandidatePath!,
                operationId);
        var service = new LibraryMissingRecordReassociationService(
            fixture.CreateReassociationStore());
        LibraryMissingReassociationResult result =
            await service.ReassociateAsync(request, token);

        Assert.Equal(
            LibraryMissingReassociationStatus.Reassociated,
            result.Status);
        Assert.True(result.CleanupComplete);
        Assert.Null(result.ErrorCode);
        Assert.Equal(seed.MetadataVersion + 1, result.NewMetadataVersion);
        MediaAssetRow asset = await fixture.ReadAssetAsync(seed.AssetId, token);
        Assert.Equal(MediaKind.Comic, asset.MediaKind);
        Assert.Equal(seed.CandidateFilename, asset.ActualFilename);
        Assert.Equal(seed.CandidateFilename, asset.RelativePath);
        Assert.Equal(seed.CandidateFilename.ToUpperInvariant(), asset.NormalizedRelativePath);
        Assert.Equal(seed.DisplayName, asset.DisplayName);
        Assert.Equal(seed.MetadataVersion + 1, asset.MetadataVersion);
        Assert.Equal(seed.LifecycleVersion, asset.LifecycleVersion);
        Assert.Equal(LibraryLifecycleState.Active, asset.LifecycleState);
        Assert.Equal(seed.Size, asset.Size);
        Assert.Equal(seed.Sha256, asset.Sha256);
        Assert.Equal(seed.CreatedAtUtc, asset.CreatedAtUtc);
        Assert.Equal(seed.SeriesId, asset.SeriesId);
        Assert.Equal(graphBefore, await fixture.ReadComicGraphAsync(seed.AssetId, token));

        MetadataDocument? metadata = await new EfMetadataStore(fixture.Factory)
            .LoadAsync(
                new MetadataOwner(MetadataOwnerKind.MediaAsset, seed.AssetId),
                token);
        Assert.NotNull(metadata);
        Assert.Equal(seed.DisplayName, metadata.DisplayName);
        Assert.Equal(seed.MetadataVersion + 1, metadata.Version);
        Assert.Equal(seed.AuthorId, Assert.Single(metadata.Authors).Id);
        Assert.Equal(seed.SeriesId, metadata.Series?.Id);
        Assert.Equal(seed.TagId, Assert.Single(metadata.Tags).Id);

        LibraryMissingReassociationOperationRow receipt =
            await fixture.ReadReceiptAsync(operationId, token);
        Assert.Equal(seed.AssetId, receipt.AssetId);
        Assert.Equal(seed.OldFilename, receipt.OldRelativePath);
        Assert.Equal(seed.CandidateFilename, receipt.NewRelativePath);
        Assert.Equal(seed.MetadataVersion, receipt.PreviousMetadataVersion);
        Assert.Equal(seed.MetadataVersion + 1, receipt.NewMetadataVersion);
        Assert.Equal(seed.Size, receipt.Size);
        Assert.Equal(seed.Sha256, receipt.Sha256);

        EfComicReadingStore reopenedStore = fixture.CreateComicStore();
        ComicVolumeState reopened =
            (await reopenedStore.LoadAsync(seed.AssetId, token))!;
        Assert.Equal(ComicVolumeStatus.Active, reopened.Status);
        Assert.Equal(seed.CandidateFilename, reopened.LibraryRelativePath);
        Assert.Equal(before.SourceVersionId, reopened.SourceVersionId);
        Assert.Equal(before.SourceManifest.SourceSha256, reopened.SourceManifest.SourceSha256);
        Assert.Equal(before.SourceManifest.SourceLength, reopened.SourceManifest.SourceLength);
        Assert.Equal(before.DisplayPageIds, reopened.DisplayPageIds);
        Assert.Equal(before.Progress, reopened.Progress);
        Assert.Equal(before.Bookmarks, reopened.Bookmarks);
        Assert.Equal(before.CurrentOrderSnapshotId, reopened.CurrentOrderSnapshotId);
        Assert.Equal(before.CanUndo, reopened.CanUndo);
        Assert.Equal(before.CanRedo, reopened.CanRedo);
        IReadOnlyList<ComicOrderSnapshot> historyAfter =
            await reopenedStore.LoadHistoryAsync(
                seed.AssetId,
                seed.SourceVersionId,
                token);
        Assert.Equal(
            historyBefore.Select(snapshot => (
                snapshot.Id,
                snapshot.Sequence,
                snapshot.Kind,
                snapshot.PageIds.ToArray(),
                snapshot.Superseded)),
            historyAfter.Select(snapshot => (
                snapshot.Id,
                snapshot.Sequence,
                snapshot.Kind,
                snapshot.PageIds.ToArray(),
                snapshot.Superseded)));

        var reading = new ComicReadingService(
            reopenedStore,
            new LibraryComicPageSource(fixture.ComicBinding, new CbzArchiveReader()));
        await using ComicReadSession session =
            await reading.OpenAsync(seed.AssetId, token);
        Assert.Equal(seed.CandidateFilename, session.Volume.LibraryRelativePath);
        Assert.Equal(sourceOrder, session.Volume.DisplayPageIds);
        using ComicPageContent page = await session.Pages.OpenPageAsync(
            sourceOrder[0],
            token);
        Assert.Equal(sourceOrder[0], page.PageId);
        using var content = new MemoryStream();
        await page.Content.CopyToAsync(content, token);
        Assert.True(content.Length > 0);

        Assert.False(File.Exists(fixture.LibraryPath(seed.OldFilename)));
        Assert.Equal(
            seed.ArchiveBytes,
            await File.ReadAllBytesAsync(
                fixture.LibraryPath(seed.CandidateFilename),
                token));

        LibraryMissingReassociationResult replay =
            await service.ReassociateAsync(request, token);
        Assert.Equal(
            LibraryMissingReassociationStatus.Reassociated,
            replay.Status);
        Assert.Equal(seed.MetadataVersion + 1, replay.NewMetadataVersion);
        Assert.Equal(1, await fixture.CountReceiptsAsync(token));
        Assert.Equal(graphBefore, await fixture.ReadComicGraphAsync(seed.AssetId, token));
    }

    [Theory]
    [InlineData("directory-source")]
    [InlineData("missing-active-version")]
    [InlineData("retired-version")]
    [InlineData("needs-reconcile-state")]
    [InlineData("source-kind-changed-state")]
    [InlineData("unknown-format")]
    [InlineData("mixed-page-shape")]
    [InlineData("source-hash-mismatch")]
    [InlineData("source-size-mismatch")]
    [InlineData("invalid-progress")]
    [InlineData("missing-snapshot")]
    [InlineData("pending-reconciliation")]
    public async Task Invalid_comic_volume_graph_is_ineligible_and_writes_nothing(
        string mutation)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync(token);
        ComicSeed seed = await fixture.SeedComicAsync(
            Guid.NewGuid(),
            "missing.cbz",
            "renamed.cbz",
            includeTaxonomy: false,
            addVolume: true,
            token);
        await fixture.ApplyComicMutationAsync(seed, mutation, token);

        LibraryMissingRecordComparisonResult comparison =
            await fixture.CompareAsync(seed, seed.CandidateFilename, token);
        Assert.False(comparison.ReassociationEligible);
        string? eligibilityError =
            comparison.ReassociationErrorCode ?? comparison.ErrorCode;
        Assert.True(
            eligibilityError is
                LibraryMissingReassociationErrorCodes.UnsupportedRecord
                or LibraryMissingCandidateComparisonErrorCodes.UnsupportedRecord);

        var service = new LibraryMissingRecordReassociationService(
            fixture.CreateReassociationStore());
        LibraryMissingReassociationResult result =
            await service.ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    seed.CandidateFilename,
                    fixture.LibraryPath(seed.CandidateFilename),
                    Guid.NewGuid()),
                token);

        Assert.Equal(LibraryMissingReassociationStatus.Rejected, result.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            result.ErrorCode);
        await fixture.AssertAssetUnchangedAsync(seed, token);
        Assert.Equal(0, await fixture.CountReceiptsAsync(token));
    }

    private sealed partial class Fixture
    {
        public async Task<ComicSeed> SeedComicAsync(
            Guid assetId,
            string oldFilename,
            string candidateFilename,
            bool includeTaxonomy,
            bool addVolume,
            CancellationToken token)
        {
            byte[] bytes = await CreateCbzAsync(token);
            string candidatePath = LibraryPath(candidateFilename);
            await File.WriteAllBytesAsync(candidatePath, bytes, token);
            string sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToUpperInvariant();
            ComicArchiveManifest manifest = await new CbzArchiveReader().IndexAsync(
                candidatePath,
                sha256,
                bytes.LongLength,
                token);
            Guid authorId = Guid.NewGuid();
            Guid seriesId = Guid.NewGuid();
            Guid tagId = Guid.NewGuid();
            string suffix = assetId.ToString("N")[..8];
            const string displayName = "D2 Comic";
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync(token);
            if (includeTaxonomy)
            {
                context.TaxonomyTerms.AddRange(
                    new TaxonomyTermRow
                    {
                        Id = authorId, Kind = "author", DisplayName = $"D2 Author {suffix}",
                        NormalizedName = $"D2 AUTHOR {suffix}", CreatedAtUtc = SeedTime, UpdatedAtUtc = SeedTime
                    },
                    new TaxonomyTermRow
                    {
                        Id = seriesId, Kind = "series", DisplayName = $"D2 Series {suffix}",
                        NormalizedName = $"D2 SERIES {suffix}", CreatedAtUtc = SeedTime, UpdatedAtUtc = SeedTime
                    },
                    new TaxonomyTermRow
                    {
                        Id = tagId, Kind = "tag", DisplayName = $"D2 Tag {suffix}",
                        NormalizedName = $"D2 TAG {suffix}", CreatedAtUtc = SeedTime, UpdatedAtUtc = SeedTime
                    });
                await context.SaveChangesAsync(token);
            }

            context.MediaAssets.Add(new MediaAssetRow
            {
                Id = assetId,
                MediaKind = MediaKind.Comic,
                ActualFilename = oldFilename,
                RelativePath = oldFilename,
                NormalizedRelativePath = oldFilename.ToUpperInvariant(),
                StorageRoot = LibraryStorageRoot.Library,
                DisplayName = displayName,
                Size = manifest.SourceLength,
                Sha256 = manifest.SourceSha256,
                SeriesId = includeTaxonomy ? seriesId : null,
                MetadataVersion = 1,
                LifecycleState = LibraryLifecycleState.Active,
                LifecycleVersion = 1,
                CreatedAtUtc = SeedTime,
                UpdatedAtUtc = SeedTime
            });
            await context.SaveChangesAsync(token);
            if (includeTaxonomy)
            {
                context.MediaAssetAuthors.Add(new MediaAssetAuthorRow
                {
                    MediaAssetId = assetId, AuthorId = authorId, Ordinal = 0
                });
                context.MediaAssetTags.Add(new MediaAssetTagRow
                {
                    MediaAssetId = assetId, TagId = tagId, Ordinal = 0
                });
                await context.SaveChangesAsync(token);
            }

            Guid versionId = Guid.Empty;
            if (addVolume)
            {
                var volume = new ComicVolumeRow
                {
                    AssetId = assetId,
                    VolumeState = "active",
                    CreatedAtUtc = SeedTime,
                    UpdatedAtUtc = SeedTime
                };
                context.ComicVolumes.Add(volume);
                await context.SaveChangesAsync(token);
                versionId = Guid.NewGuid();
                var version = new ComicSourceVersionRow
                {
                    Id = versionId,
                    ComicAssetId = assetId,
                    ComicVolume = volume,
                    SourceSha256 = manifest.SourceSha256,
                    SourceLength = manifest.SourceLength,
                    SourceKind = nameof(ComicSourceKind.CbzArchive),
                    ManifestVersion = 1,
                    OrderVersion = 0,
                    HistoryVersion = 0,
                    CreatedAtUtc = SeedTime
                };
                Dictionary<Guid, int> naturalDisplay = manifest.NaturalPageIds
                    .Select((id, index) => (id, index))
                    .ToDictionary(item => item.id, item => item.index);
                foreach (ComicPageManifest page in manifest.Pages)
                {
                    version.Pages.Add(new ComicPageRow
                    {
                        Id = page.PageId,
                        SourceVersionId = version.Id,
                        SourceVersion = version,
                        EntryIndex = page.EntryIndex,
                        EntryName = page.EntryName,
                        SourceOrder = page.SourceOrder,
                        DisplayOrder = naturalDisplay[page.PageId],
                        ImageFormat = page.Format.ToString().ToLowerInvariant(),
                        Length = page.Length,
                        CompressedLength = page.CompressedLength,
                        Crc32 = page.Crc32,
                        ArchiveEntryIndex = page.EntryIndex,
                        ArchiveCompressedLength = page.CompressedLength,
                        ArchiveCrc32 = page.Crc32,
                        Width = page.Width,
                        Height = page.Height,
                        ContentSha256 = null
                    });
                }
                var snapshot = new ComicOrderSnapshotRow
                {
                    Id = Guid.NewGuid(),
                    SourceVersionId = version.Id,
                    SourceVersion = version,
                    Sequence = 0,
                    DisplayPageIdsJson = JsonSerializer.Serialize(manifest.NaturalPageIds),
                    OrderKind = "natural",
                    CreatedAtUtc = SeedTime
                };
                version.OrderSnapshots.Add(snapshot);
                version.Progress = new ComicReadingProgressRow
                {
                    SourceVersionId = version.Id,
                    SourceVersion = version,
                    CurrentPageId = null,
                    PageOffset = 0,
                    IsCompleted = false,
                    ProgressVersion = 0,
                    UpdatedAtUtc = SeedTime
                };
                context.ComicSourceVersions.Add(version);
                context.ComicOrderSnapshots.Add(snapshot);
                context.ComicReadingProgress.Add(version.Progress);
                await context.SaveChangesAsync(token);
                version.CurrentOrderSnapshotId = snapshot.Id;
                await context.SaveChangesAsync(token);
                volume.ActiveSourceVersionId = version.Id;
                volume.ActiveSourceVersion = version;
                await context.SaveChangesAsync(token);
            }

            return new ComicSeed(
                assetId,
                oldFilename,
                candidateFilename,
                displayName,
                SeedTime,
                1,
                1,
                manifest.SourceLength,
                manifest.SourceSha256,
                bytes,
                manifest,
                versionId,
                authorId,
                seriesId,
                tagId);
        }

        public async Task<PlainSeed> SeedPlainAssetAsync(
            Guid assetId,
            MediaKind mediaKind,
            string oldFilename,
            string candidateFilename,
            CancellationToken token)
        {
            byte[] bytes = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            await File.WriteAllBytesAsync(LibraryPath(candidateFilename), bytes, token);
            string sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToUpperInvariant();
            const string displayName = "D2 Plain";
            await using MediaDesktopDbContext context = await Factory.CreateDbContextAsync(token);
            context.MediaAssets.Add(new MediaAssetRow
            {
                Id = assetId,
                MediaKind = mediaKind,
                ActualFilename = oldFilename,
                RelativePath = oldFilename,
                NormalizedRelativePath = oldFilename.ToUpperInvariant(),
                StorageRoot = LibraryStorageRoot.Library,
                DisplayName = displayName,
                Size = bytes.LongLength,
                Sha256 = sha256,
                MetadataVersion = 1,
                LifecycleState = LibraryLifecycleState.Active,
                LifecycleVersion = 1,
                CreatedAtUtc = SeedTime,
                UpdatedAtUtc = SeedTime
            });
            await context.SaveChangesAsync(token);
            return new PlainSeed(
                assetId, oldFilename, candidateFilename, displayName,
                SeedTime, 1, 1, bytes.LongLength, sha256, bytes);
        }
    }

    private static LibraryLifecycleHostScope HostScope() =>
        new(
            SpaceIdentityState.Assigned,
            new SpaceId(Guid.Parse(
                "2a000000-0000-4000-8000-000000000002")),
            Guid.Parse("2a000000-0000-4000-8000-000000000003"));

    private sealed record ComicSeed(
        Guid AssetId,
        string OldFilename,
        string CandidateFilename,
        string DisplayName,
        DateTimeOffset CreatedAtUtc,
        long MetadataVersion,
        long LifecycleVersion,
        long Size,
        string Sha256,
        byte[] ArchiveBytes,
        ComicArchiveManifest Manifest,
        Guid SourceVersionId,
        Guid AuthorId,
        Guid SeriesId,
        Guid TagId);

    private sealed record PlainSeed(
        Guid AssetId,
        string OldFilename,
        string CandidateFilename,
        string DisplayName,
        DateTimeOffset CreatedAtUtc,
        long MetadataVersion,
        long LifecycleVersion,
        long Size,
        string Sha256,
        byte[] Bytes);

    private sealed partial class Fixture : IAsyncDisposable
    {
        private Fixture(
            string root,
            string dataRoot,
            string libraryDirectory,
            string databasePath,
            IDbContextFactory<MediaDesktopDbContext> factory)
        {
            _root = root;
            DataRoot = dataRoot;
            LibraryDirectory = libraryDirectory;
            DatabasePath = databasePath;
            Factory = factory;
        }

        private readonly string _root;

        public string DataRoot { get; }

        public string LibraryDirectory { get; }

        public string DatabasePath { get; }

        public IDbContextFactory<MediaDesktopDbContext> Factory { get; }

        public ComicLibraryBinding ComicBinding =>
            new(DatabasePath, LibraryDirectory);

        public static async Task<Fixture> CreateAsync(CancellationToken token)
        {
            string root = Directory.CreateTempSubdirectory("tf-d2-comic-").FullName;
            string dataRoot = Path.Combine(root, "space");
            string libraryDirectory = Path.Combine(root, "library");
            string inboxDirectory = Path.Combine(root, "inbox");
            string workDirectory = Path.Combine(root, "work");
            string databaseDirectory = Path.Combine(dataRoot, "database");
            Directory.CreateDirectory(libraryDirectory);
            Directory.CreateDirectory(inboxDirectory);
            Directory.CreateDirectory(workDirectory);
            Directory.CreateDirectory(databaseDirectory);
            string databasePath = Path.Combine(databaseDirectory, "space.db");
            var options = new DbContextOptionsBuilder<MediaDesktopDbContext>()
                .UseSqlite(new SqliteConnectionStringBuilder
                {
                    DataSource = databasePath,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Pooling = false
                }.ToString())
                .Options;
            var factory = new ContextFactory(options);
            var fixture = new Fixture(
                root,
                dataRoot,
                libraryDirectory,
                databasePath,
                factory);
            await using MediaDesktopDbContext context =
                await factory.CreateDbContextAsync(token);
            await context.Database.MigrateAsync(token);
            context.AppSettings.Add(new AppSettingsRow
            {
                Id = 1,
                InboxDirectory = inboxDirectory,
                LibraryDirectory = libraryDirectory,
                WorkDirectory = workDirectory,
                AutoScanEnabled = false,
                PageRefreshEnabled = false,
                AutoScanIntervalSeconds = RefreshSchedule.DefaultIntervalSeconds,
                PageRefreshIntervalSeconds = RefreshSchedule.DefaultIntervalSeconds,
                UpdatedAtUtc = SeedTime
            });
            await context.SaveChangesAsync(token);
            return fixture;
        }

        public string LibraryPath(string filename) =>
            Path.Combine(LibraryDirectory, filename);

        public LibraryMissingRecordComparisonService CreateComparisonService() =>
            new(
                new EfLibraryQueryStore(Factory),
                new EfDirectorySettingsStore(Factory),
                new LocalLibraryAvailabilityProbe(Factory),
                new Win32LibraryPathIdentityComparer(),
                new EfLibraryMissingRecordComicVolumeProbe(Factory));

        public EfLibraryMissingRecordStore CreateReassociationStore(
            LibraryLifecycleStatus reassociationStatus =
                LibraryLifecycleStatus.Ready) =>
            new(
                Factory,
                new LocalLibraryAvailabilityProbe(Factory),
                new ReassociationGrantFactory(
                    DatabasePath,
                    DataRoot,
                    LibraryDirectory,
                    HostScope(),
                    reassociationStatus));

        public EfComicReadingStore CreateComicStore() =>
            new(Factory, ComicBinding);

    }

    [Fact]
    public async Task Missing_volume_is_ineligible_and_writes_nothing()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync(token);
        ComicSeed seed = await fixture.SeedComicAsync(
            Guid.NewGuid(),
            "missing.cbz",
            "renamed.cbz",
            includeTaxonomy: false,
            addVolume: false,
            token);

        LibraryMissingRecordComparisonResult comparison =
            await fixture.CompareAsync(seed, seed.CandidateFilename, token);
        Assert.False(comparison.ReassociationEligible);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            comparison.ReassociationErrorCode);

        LibraryMissingReassociationResult result =
            await new LibraryMissingRecordReassociationService(
                fixture.CreateReassociationStore()).ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    seed.CandidateFilename,
                    fixture.LibraryPath(seed.CandidateFilename),
                    Guid.NewGuid()),
                token);

        Assert.Equal(LibraryMissingReassociationStatus.Rejected, result.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            result.ErrorCode);
        await fixture.AssertAssetUnchangedAsync(seed, token);
        Assert.Equal(0, await fixture.CountReceiptsAsync(token));
    }

    [Fact]
    public async Task Active_source_version_from_another_asset_is_ineligible_and_writes_nothing()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync(token);
        ComicSeed first = await fixture.SeedComicAsync(
            Guid.NewGuid(), "first.cbz", "first-renamed.cbz", false, true, token);
        ComicSeed second = await fixture.SeedComicAsync(
            Guid.NewGuid(), "second.cbz", "second-renamed.cbz", false, true, token);
        await fixture.SetActiveSourceVersionAsync(first.AssetId, second.SourceVersionId, token);

        LibraryMissingRecordComparisonResult comparison =
            await fixture.CompareAsync(first, first.CandidateFilename, token);
        Assert.False(comparison.ReassociationEligible);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            comparison.ReassociationErrorCode);

        LibraryMissingReassociationResult result =
            await new LibraryMissingRecordReassociationService(
                fixture.CreateReassociationStore()).ReassociateAsync(
                fixture.ReassociationRequest(
                    first,
                    first.CandidateFilename,
                    fixture.LibraryPath(first.CandidateFilename),
                    Guid.NewGuid()),
                token);
        Assert.Equal(LibraryMissingReassociationStatus.Rejected, result.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            result.ErrorCode);
        await fixture.AssertAssetUnchangedAsync(first, token);
        Assert.Equal(0, await fixture.CountReceiptsAsync(token));
    }

    [Theory]
    [InlineData("needsreconcile")]
    [InlineData("retire-source")]
    public async Task Commit_revalidates_comic_volume_after_proposal(string mutation)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync(token);
        ComicSeed seed = await fixture.SeedComicAsync(
            Guid.NewGuid(), "missing.cbz", "renamed.cbz", false, true, token);
        LibraryMissingRecordComparisonResult comparison =
            await fixture.CompareAsync(seed, seed.CandidateFilename, token);
        Assert.True(comparison.ReassociationEligible);

        await fixture.ApplyComicMutationAsync(seed, mutation, token);
        LibraryMissingReassociationResult result =
            await new LibraryMissingRecordReassociationService(
                fixture.CreateReassociationStore()).ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    seed.CandidateFilename,
                    comparison.CandidatePath!,
                    Guid.NewGuid()),
                token);

        Assert.Equal(LibraryMissingReassociationStatus.Rejected, result.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            result.ErrorCode);
        await fixture.AssertAssetUnchangedAsync(seed, token);
        Assert.Equal(0, await fixture.CountReceiptsAsync(token));
    }

    [Fact]
    public async Task Non_comic_record_with_a_comic_volume_stays_unsupported()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync(token);
        PlainSeed seed = await fixture.SeedPlainAssetAsync(
            Guid.NewGuid(),
            MediaKind.Image,
            "missing.png",
            "renamed.png",
            token);
        await fixture.AttachStrayComicVolumeAsync(seed.AssetId, token);

        LibraryMissingRecordComparisonResult comparison =
            await fixture.CompareAsync(seed, seed.CandidateFilename, token);
        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            comparison.Status);
        Assert.False(comparison.ReassociationEligible);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            comparison.ReassociationErrorCode);

        LibraryMissingReassociationResult result =
            await new LibraryMissingRecordReassociationService(
                fixture.CreateReassociationStore()).ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    seed.CandidateFilename,
                    fixture.LibraryPath(seed.CandidateFilename),
                    Guid.NewGuid()),
                token);
        Assert.Equal(LibraryMissingReassociationStatus.Rejected, result.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            result.ErrorCode);
        MediaAssetRow row = await fixture.ReadAssetAsync(seed.AssetId, token);
        Assert.Equal(seed.OldFilename, row.ActualFilename);
        Assert.Equal(seed.MetadataVersion, row.MetadataVersion);
        Assert.Equal(0, await fixture.CountReceiptsAsync(token));
    }

    [Fact]
    public async Task Comic_reassociation_honors_blocked_host_reassociation_lease_without_writes()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync(token);
        ComicSeed seed = await fixture.SeedComicAsync(
            Guid.NewGuid(), "missing.cbz", "renamed.cbz", false, true, token);
        LibraryMissingRecordComparisonResult comparison =
            await fixture.CompareAsync(seed, seed.CandidateFilename, token);
        Assert.True(comparison.ReassociationEligible);

        LibraryMissingReassociationResult result =
            await new LibraryMissingRecordReassociationService(
                fixture.CreateReassociationStore(LibraryLifecycleStatus.Blocked))
            .ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    seed.CandidateFilename,
                    comparison.CandidatePath!,
                    Guid.NewGuid()),
                token);

        Assert.Equal(LibraryMissingReassociationStatus.Rejected, result.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.ActiveOperation,
            result.ErrorCode);
        await fixture.AssertAssetUnchangedAsync(seed, token);
        Assert.Equal(0, await fixture.CountReceiptsAsync(token));
    }

    [Fact]
    public async Task Archived_comic_is_rejected_without_writes()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync(token);
        ComicSeed seed = await fixture.SeedComicAsync(
            Guid.NewGuid(), "missing.cbz", "renamed.cbz", false, true, token);
        await fixture.SetLifecycleStateAsync(
            seed.AssetId,
            LibraryLifecycleState.Archived,
            token);

        LibraryMissingRecordComparisonResult comparison =
            await fixture.CompareAsync(seed, seed.CandidateFilename, token);
        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Unverifiable,
            comparison.Status);
        Assert.False(comparison.ReassociationEligible);
        Assert.Equal(
            LibraryMissingCandidateComparisonErrorCodes.RecordChanged,
            comparison.ErrorCode);

        LibraryMissingReassociationResult result =
            await new LibraryMissingRecordReassociationService(
                fixture.CreateReassociationStore()).ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    seed.CandidateFilename,
                    fixture.LibraryPath(seed.CandidateFilename),
                    Guid.NewGuid()),
                token);
        Assert.Equal(LibraryMissingReassociationStatus.Rejected, result.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.VersionConflict,
            result.ErrorCode);
        await fixture.AssertAssetUnchangedAsync(
            seed,
            token,
            LibraryLifecycleState.Archived);
        Assert.Equal(0, await fixture.CountReceiptsAsync(token));
    }

    private sealed partial class Fixture
    {
        public async Task AttachStrayComicVolumeAsync(Guid assetId, CancellationToken token)
        {
            await using MediaDesktopDbContext context = await Factory.CreateDbContextAsync(token);
            context.ComicVolumes.Add(new ComicVolumeRow
            {
                AssetId = assetId,
                VolumeState = "active",
                CreatedAtUtc = SeedTime,
                UpdatedAtUtc = SeedTime
            });
            await context.SaveChangesAsync(token);
        }

        public async Task ApplyComicMutationAsync(
            ComicSeed seed,
            string mutation,
            CancellationToken token)
        {
            await using MediaDesktopDbContext context = await Factory.CreateDbContextAsync(token);
            ComicVolumeRow volume = await context.ComicVolumes
                .SingleAsync(row => row.AssetId == seed.AssetId, token);
            ComicSourceVersionRow? version = seed.SourceVersionId == Guid.Empty
                ? null
                : await context.ComicSourceVersions
                    .Include(row => row.Pages)
                    .Include(row => row.Progress)
                    .SingleAsync(row => row.Id == seed.SourceVersionId, token);
            switch (mutation)
            {
                case "directory-source":
                    var directoryVersion = new ComicSourceVersionRow
                    {
                        Id = Guid.NewGuid(),
                        ComicAssetId = seed.AssetId,
                        ComicVolume = volume,
                        SourceSha256 = new string('F', 64),
                        SourceLength = seed.Size,
                        SourceKind = nameof(ComicSourceKind.ImageDirectory),
                        ManifestVersion = 1,
                        OrderVersion = 0,
                        HistoryVersion = 0,
                        CreatedAtUtc = SeedTime
                    };
                    context.ComicSourceVersions.Add(directoryVersion);
                    await context.SaveChangesAsync(token);
                    volume.ActiveSourceVersionId = directoryVersion.Id;
                    break;
                case "missing-active-version":
                    volume.ActiveSourceVersionId = null;
                    break;
                case "retired-version":
                case "retire-source":
                    version!.RetiredAtUtc = SeedTime;
                    break;
                case "needs-reconcile-state":
                case "needsreconcile":
                    volume.VolumeState = "needsreconcile";
                    break;
                case "source-kind-changed-state":
                    volume.VolumeState = "sourcekindchanged";
                    break;
                case "unknown-format":
                    version!.Pages.First().ImageFormat = "webp";
                    break;
                case "mixed-page-shape":
                    ComicPageRow mixed = version!.Pages.First();
                    mixed.ArchiveEntryIndex = null;
                    mixed.ArchiveCompressedLength = null;
                    mixed.ArchiveCrc32 = null;
                    break;
                case "source-hash-mismatch":
                    version!.SourceSha256 = new string('E', 64);
                    break;
                case "source-size-mismatch":
                    version!.SourceLength += 1;
                    break;
                case "invalid-progress":
                    version!.Progress!.CurrentPageId = null;
                    version.Progress.PageOffset = 0.5;
                    break;
                case "missing-snapshot":
                    version!.CurrentOrderSnapshotId = null;
                    break;
                case "pending-reconciliation":
                    var otherVersion = new ComicSourceVersionRow
                    {
                        Id = Guid.NewGuid(),
                        ComicAssetId = seed.AssetId,
                        ComicVolume = volume,
                        SourceSha256 = new string('F', 64),
                        SourceLength = seed.Size,
                        SourceKind = nameof(ComicSourceKind.CbzArchive),
                        ManifestVersion = 1,
                        OrderVersion = 0,
                        HistoryVersion = 0,
                        CreatedAtUtc = SeedTime
                    };
                    context.ComicSourceVersions.Add(otherVersion);
                    await context.SaveChangesAsync(token);
                    context.ComicReconciliations.Add(new ComicReconciliationRow
                    {
                        Id = Guid.NewGuid(),
                        ComicAssetId = seed.AssetId,
                        ComicVolume = volume,
                        PreviousSourceVersionId = seed.SourceVersionId,
                        CurrentSourceVersionId = otherVersion.Id,
                        State = "needsreconcile",
                        DecisionVersion = 0,
                        CreatedAtUtc = SeedTime,
                        UpdatedAtUtc = SeedTime
                    });
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(mutation));
            }
            await context.SaveChangesAsync(token);
        }

        public async Task SetActiveSourceVersionAsync(
            Guid assetId,
            Guid versionId,
            CancellationToken token)
        {
            await using MediaDesktopDbContext context = await Factory.CreateDbContextAsync(token);
            // Simulate a corrupted/restored database that lacks the schema trigger
            // so the application-level ownership check is exercised directly.
            await context.Database.ExecuteSqlRawAsync(
                """DROP TRIGGER IF EXISTS "TR_comic_volumes_active_source_same_asset_update";""",
                token);
            ComicVolumeRow volume = await context.ComicVolumes
                .SingleAsync(row => row.AssetId == assetId, token);
            volume.ActiveSourceVersionId = versionId;
            await context.SaveChangesAsync(token);
        }

        public async Task SetLifecycleStateAsync(
            Guid assetId,
            LibraryLifecycleState state,
            CancellationToken token)
        {
            await using MediaDesktopDbContext context = await Factory.CreateDbContextAsync(token);
            MediaAssetRow asset = await context.MediaAssets
                .SingleAsync(row => row.Id == assetId, token);
            asset.LifecycleState = state;
            await context.SaveChangesAsync(token);
        }
    }

    private sealed partial class Fixture
    {
        public async Task<LibraryMissingRecordComparisonResult> CompareAsync(
            ComicSeed seed,
            string candidateFilename,
            CancellationToken token) =>
            await CreateComparisonService().CompareAsync(
                new LibraryMissingRecordComparisonRequest(
                    seed.AssetId,
                    seed.OldFilename,
                    seed.DisplayName,
                    seed.OldFilename,
                    seed.MetadataVersion,
                    seed.CreatedAtUtc,
                    seed.LifecycleVersion,
                    LibraryDirectory,
                    LibraryPath(candidateFilename)),
                token);

        public async Task<LibraryMissingRecordComparisonResult> CompareAsync(
            PlainSeed seed,
            string candidateFilename,
            CancellationToken token) =>
            await CreateComparisonService().CompareAsync(
                new LibraryMissingRecordComparisonRequest(
                    seed.AssetId,
                    seed.OldFilename,
                    seed.DisplayName,
                    seed.OldFilename,
                    seed.MetadataVersion,
                    seed.CreatedAtUtc,
                    seed.LifecycleVersion,
                    LibraryDirectory,
                    LibraryPath(candidateFilename)),
                token);

        public LibraryMissingRecordReassociationRequest ReassociationRequest(
            ComicSeed seed,
            string targetFilename,
            string candidatePath,
            Guid operationId) =>
            new(
                operationId,
                seed.AssetId,
                seed.OldFilename,
                seed.DisplayName,
                LibraryDirectory,
                seed.OldFilename,
                targetFilename,
                seed.MetadataVersion,
                seed.LifecycleVersion,
                seed.Size,
                seed.Sha256,
                candidatePath,
                LibraryStorageRoot.Library);

        public LibraryMissingRecordReassociationRequest ReassociationRequest(
            PlainSeed seed,
            string targetFilename,
            string candidatePath,
            Guid operationId) =>
            new(
                operationId,
                seed.AssetId,
                seed.OldFilename,
                seed.DisplayName,
                LibraryDirectory,
                seed.OldFilename,
                targetFilename,
                seed.MetadataVersion,
                seed.LifecycleVersion,
                seed.Size,
                seed.Sha256,
                candidatePath,
                LibraryStorageRoot.Library);

        public async Task<MediaAssetRow> ReadAssetAsync(Guid assetId, CancellationToken token)
        {
            await using MediaDesktopDbContext context = await Factory.CreateDbContextAsync(token);
            return await context.MediaAssets.AsNoTracking()
                .SingleAsync(row => row.Id == assetId, token);
        }

        public async Task<LibraryMissingReassociationOperationRow> ReadReceiptAsync(
            Guid operationId,
            CancellationToken token)
        {
            await using MediaDesktopDbContext context = await Factory.CreateDbContextAsync(token);
            return await context.LibraryMissingReassociationOperations.AsNoTracking()
                .SingleAsync(row => row.OperationId == operationId, token);
        }

        public async Task<long> CountReceiptsAsync(CancellationToken token)
        {
            await using MediaDesktopDbContext context = await Factory.CreateDbContextAsync(token);
            return await context.LibraryMissingReassociationOperations.LongCountAsync(token);
        }

        public async Task AssertAssetUnchangedAsync(
            ComicSeed seed,
            CancellationToken token,
            LibraryLifecycleState expectedLifecycleState =
                LibraryLifecycleState.Active)
        {
            MediaAssetRow row = await ReadAssetAsync(seed.AssetId, token);
            Assert.Equal(MediaKind.Comic, row.MediaKind);
            Assert.Equal(seed.OldFilename, row.ActualFilename);
            Assert.Equal(seed.OldFilename, row.RelativePath);
            Assert.Equal(seed.OldFilename.ToUpperInvariant(), row.NormalizedRelativePath);
            Assert.Equal(seed.DisplayName, row.DisplayName);
            Assert.Equal(seed.MetadataVersion, row.MetadataVersion);
            Assert.Equal(seed.LifecycleVersion, row.LifecycleVersion);
            Assert.Equal(expectedLifecycleState, row.LifecycleState);
            Assert.Equal(seed.Size, row.Size);
            Assert.Equal(seed.Sha256, row.Sha256);
        }
    }

    private sealed partial class Fixture
    {
        public async Task<string> ReadComicGraphAsync(Guid assetId, CancellationToken token)
        {
            await using MediaDesktopDbContext context = await Factory.CreateDbContextAsync(token);
            ComicVolumeRow volume = await context.ComicVolumes.AsNoTracking()
                .SingleAsync(row => row.AssetId == assetId, token);
            Guid versionId = volume.ActiveSourceVersionId
                ?? throw new InvalidOperationException("fixture.comic_version_missing");
            ComicSourceVersionRow version = await context.ComicSourceVersions.AsNoTracking()
                .SingleAsync(row => row.Id == versionId, token);
            ComicPageRow[] pages = await context.ComicPages.AsNoTracking()
                .Where(row => row.SourceVersionId == versionId)
                .OrderBy(row => row.Id)
                .ToArrayAsync(token);
            ComicOrderSnapshotRow[] snapshots = await context.ComicOrderSnapshots.AsNoTracking()
                .Where(row => row.SourceVersionId == versionId)
                .OrderBy(row => row.Id)
                .ToArrayAsync(token);
            ComicReadingProgressRow? progress = await context.ComicReadingProgress.AsNoTracking()
                .SingleOrDefaultAsync(row => row.SourceVersionId == versionId, token);
            ComicBookmarkRow[] bookmarks = await context.ComicBookmarks.AsNoTracking()
                .Where(row => row.SourceVersionId == versionId)
                .OrderBy(row => row.Id)
                .ToArrayAsync(token);
            return JsonSerializer.Serialize(new
            {
                volume = new
                {
                    volume.AssetId,
                    volume.ActiveSourceVersionId,
                    volume.VolumeState,
                    volume.CreatedAtUtc,
                    volume.UpdatedAtUtc
                },
                version = new
                {
                    version.Id,
                    version.ComicAssetId,
                    version.SourceSha256,
                    version.SourceLength,
                    version.SourceKind,
                    version.ManifestVersion,
                    version.OrderVersion,
                    version.HistoryVersion,
                    version.CurrentOrderSnapshotId,
                    version.CreatedAtUtc,
                    version.RetiredAtUtc
                },
                pages = pages.Select(page => new
                {
                    page.Id,
                    page.SourceVersionId,
                    page.EntryIndex,
                    page.EntryName,
                    page.SourceOrder,
                    page.DisplayOrder,
                    page.ImageFormat,
                    page.Length,
                    page.CompressedLength,
                    page.Crc32,
                    page.ArchiveEntryIndex,
                    page.ArchiveCompressedLength,
                    page.ArchiveCrc32,
                    page.Width,
                    page.Height,
                    page.ContentSha256
                }).ToArray(),
                snapshots = snapshots.Select(row => new
                {
                    row.Id,
                    row.SourceVersionId,
                    row.Sequence,
                    row.DisplayPageIdsJson,
                    row.OrderKind,
                    row.CreatedAtUtc,
                    row.SupersededAtUtc
                }).ToArray(),
                progress = progress is null ? null : new
                {
                    progress.SourceVersionId,
                    progress.CurrentPageId,
                    progress.PageOffset,
                    progress.IsCompleted,
                    progress.ProgressVersion,
                    progress.UpdatedAtUtc
                },
                bookmarks = bookmarks.Select(row => new
                {
                    row.Id,
                    row.SourceVersionId,
                    row.PageId,
                    row.PageOffset,
                    row.Label,
                    row.CreatedAtUtc,
                    row.UpdatedAtUtc
                }).ToArray()
            });
        }

        public ValueTask DisposeAsync()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
            return ValueTask.CompletedTask;
        }

        private static async Task<byte[]> CreateCbzAsync(CancellationToken token)
        {
            using var memory = new MemoryStream();
            using (var archive = new ZipArchive(
                       memory,
                       ZipArchiveMode.Create,
                       leaveOpen: true,
                       Encoding.UTF8))
            {
                foreach (string name in new[] { "10.png", "2.png", "3.png" })
                {
                    ZipArchiveEntry entry = archive.CreateEntry(
                        name,
                        CompressionLevel.Optimal);
                    await using Stream output = entry.Open();
                    await output.WriteAsync(Png(), token);
                }
            }
            return memory.ToArray();
        }

        private static byte[] Png()
        {
            using var output = new MemoryStream();
            output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            byte[] header = new byte[13];
            BinaryPrimitives.WriteInt32BigEndian(header, 1);
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), 1);
            header[8] = 8;
            header[9] = 6;
            WriteChunk(output, "IHDR", header);
            using var encoded = new MemoryStream();
            using (var zlib = new ZLibStream(
                       encoded,
                       CompressionLevel.Fastest,
                       leaveOpen: true))
            {
                zlib.Write(new byte[] { 0, 0, 0, 0, 255 });
            }
            WriteChunk(output, "IDAT", encoded.ToArray());
            WriteChunk(output, "IEND", []);
            return output.ToArray();
        }

        private static void WriteChunk(Stream output, string kind, byte[] data)
        {
            byte[] type = Encoding.ASCII.GetBytes(kind);
            byte[] word = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
            output.Write(word);
            output.Write(type);
            output.Write(data);
            uint crc = uint.MaxValue;
            foreach (byte value in type.Concat(data))
            {
                crc ^= value;
                for (int bit = 0; bit < 8; bit++)
                {
                    crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320);
                }
            }
            BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
            output.Write(word);
        }
    }

    private sealed class ContextFactory(
        DbContextOptions<MediaDesktopDbContext> options)
        : IDbContextFactory<MediaDesktopDbContext>
    {
        public MediaDesktopDbContext CreateDbContext() => new(options);

        public Task<MediaDesktopDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new MediaDesktopDbContext(options));
        }
    }

    private sealed class ReassociationGrantFactory : ILibraryLifecycleHostGrantFactory
    {
        private readonly string _databasePath;
        private readonly LibraryLifecycleHostScope _scope;
        private readonly LibraryLifecycleStatus _reassociationStatus;
        private readonly RootIdentitySnapshot _dataRoot;
        private readonly RootIdentitySnapshot _libraryRoot;

        public ReassociationGrantFactory(
            string databasePath,
            string dataRootPath,
            string libraryRootPath,
            LibraryLifecycleHostScope scope,
            LibraryLifecycleStatus reassociationStatus)
        {
            _databasePath = databasePath;
            _scope = scope;
            _reassociationStatus = reassociationStatus;
            var resolver = new Win32RootIdentityResolver();
            using IRootIdentityHandle dataRoot = resolver.Resolve(dataRootPath);
            using IRootIdentityHandle libraryRoot = resolver.Resolve(libraryRootPath);
            _dataRoot = dataRoot.Snapshot;
            _libraryRoot = libraryRoot.Snapshot;
        }

        public ValueTask<ILibraryLifecycleHostGrant> AcquireAsync(
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<ILibraryLifecycleHostGrant>(
                new Grant(
                    _scope,
                    _databasePath,
                    _dataRoot,
                    _libraryRoot,
                    _reassociationStatus));
        }
    }

    private sealed class Grant(
        LibraryLifecycleHostScope scope,
        string databasePath,
        RootIdentitySnapshot dataRoot,
        RootIdentitySnapshot libraryRoot,
        LibraryLifecycleStatus reassociationStatus)
        : ILibraryLifecycleHostGrant
    {
        private int _disposed;

        public LibraryLifecycleHostScope Scope { get; } = scope;

        public RootIdentitySnapshot DataRoot { get; } = dataRoot;

        public RootIdentitySnapshot? LibraryRoot { get; } = libraryRoot;

        public string DatabasePath { get; } = databasePath;

        public void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(
                Volatile.Read(ref _disposed) != 0,
                this);
        }

        public ValueTask<LibraryLifecycleMutationUseResult>
            TryAcquireMutationAsync(
                Guid assetId,
                string normalizedRelativePath,
                CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<LibraryLifecycleReassociationMutationUseResult>
            TryAcquireReassociationMutationAsync(
                Guid assetId,
                string normalizedSourceRelativePath,
                string normalizedTargetRelativePath,
                CancellationToken cancellationToken)
        {
            EnsureActive();
            cancellationToken.ThrowIfCancellationRequested();
            if (reassociationStatus != LibraryLifecycleStatus.Ready)
            {
                return ValueTask.FromResult(
                    new LibraryLifecycleReassociationMutationUseResult(
                        reassociationStatus,
                        null,
                        [new LibraryLifecycleIssue(LibraryLifecycleCode.ActiveWork)]));
            }

            return ValueTask.FromResult(
                new LibraryLifecycleReassociationMutationUseResult(
                    LibraryLifecycleStatus.Ready,
                    new ReassociationMutationUse(
                        Scope,
                        assetId,
                        normalizedSourceRelativePath,
                        normalizedTargetRelativePath),
                    []));
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _disposed, 1);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ReassociationMutationUse(
        LibraryLifecycleHostScope scope,
        Guid assetId,
        string normalizedRelativePath,
        string targetNormalizedRelativePath)
        : ILibraryLifecycleReassociationMutationUse
    {
        private int _disposed;

        public LibraryLifecycleHostScope Scope { get; } = scope;

        public Guid AssetId { get; } = assetId;

        public string NormalizedRelativePath { get; } = normalizedRelativePath;

        public string TargetNormalizedRelativePath { get; } = targetNormalizedRelativePath;

        public void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(
                Volatile.Read(ref _disposed) != 0,
                this);
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Exchange(ref _disposed, 1);
            return ValueTask.CompletedTask;
        }
    }
}
