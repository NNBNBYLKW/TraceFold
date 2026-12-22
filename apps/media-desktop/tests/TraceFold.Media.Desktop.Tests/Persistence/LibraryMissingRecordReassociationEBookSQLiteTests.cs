using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Application.Metadata;
using TraceFold.Media.Application.Reading;
using TraceFold.Media.Application.Settings;
using TraceFold.Media.Application.Spaces;
using TraceFold.Media.Infrastructure.Filesystem;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Spaces;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Persistence;

public sealed class LibraryMissingRecordReassociationEBookSQLiteTests
{
    private static readonly DateTimeOffset SeedTime =
        DateTimeOffset.Parse("2026-12-18T12:00:00Z");

    [Theory]
    [InlineData("book.pdf", "renamed.PDF", EBookFormat.Pdf)]
    [InlineData("book.epub", "renamed.epub", EBookFormat.Epub)]
    public async Task Real_sqlite_reassociation_preserves_ebook_identity_bookmarks_progress_and_taxonomy(
        string oldFilename,
        string candidateFilename,
        EBookFormat format)
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync();
        AssetSeed seed = await fixture.SeedAssetAsync(
            Guid.NewGuid(),
            MediaKind.EBook,
            oldFilename,
            candidateFilename,
            Fixture.SampleBytes(),
            includeTaxonomy: true,
            cancellationToken);
        var bookmarkStore = new EfEBookReaderBookmarkStore(fixture.Factory);
        EBookReaderBookmarkAddResult added = await bookmarkStore.AddAsync(
            seed.AssetId,
            seed.Size,
            seed.Sha256,
            format,
            4,
            10,
            "Keep this bookmark",
            cancellationToken);
        Assert.Equal(EBookReaderBookmarkAddStatus.Added, added.Status);
        Assert.NotNull(added.Bookmark);
        var progressStore = new EfEBookReaderProgressStore(fixture.Factory);
        EBookReaderProgressSaveResult saved = await progressStore.SaveAsync(
            seed.AssetId,
            seed.Size,
            seed.Sha256,
            format,
            6,
            10,
            cancellationToken);
        Assert.Equal(EBookReaderProgressSaveStatus.Saved, saved.Status);

        LibraryMissingRecordComparisonResult comparison =
            await fixture.CompareAsync(
                seed,
                candidateFilename,
                cancellationToken);
        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            comparison.Status);
        Assert.True(comparison.ReassociationEligible);
        Assert.Equal(
            candidateFilename,
            comparison.CandidateRelativePath);
        Assert.Null(comparison.ReassociationErrorCode);
        Assert.NotNull(comparison.CandidatePath);

        Guid operationId = Guid.NewGuid();
        LibraryMissingRecordReassociationRequest request =
            fixture.ReassociationRequest(
                seed,
                candidateFilename,
                comparison.CandidatePath!,
                operationId);
        var store = fixture.CreateReassociationStore();
        var service = new LibraryMissingRecordReassociationService(store);

        LibraryMissingReassociationResult reassociated =
            await service.ReassociateAsync(request, cancellationToken);

        Assert.Equal(
            LibraryMissingReassociationStatus.Reassociated,
            reassociated.Status);
        Assert.True(reassociated.CleanupComplete);
        Assert.Null(reassociated.ErrorCode);
        Assert.Equal(seed.MetadataVersion + 1, reassociated.NewMetadataVersion);
        MediaAssetRow row = await fixture.ReadAssetAsync(
            seed.AssetId,
            cancellationToken);
        Assert.Equal(MediaKind.EBook, row.MediaKind);
        Assert.Equal(candidateFilename, row.ActualFilename);
        Assert.Equal(candidateFilename, row.RelativePath);
        Assert.Equal(candidateFilename.ToUpperInvariant(), row.NormalizedRelativePath);
        Assert.Equal(seed.DisplayName, row.DisplayName);
        Assert.Equal(seed.MetadataVersion + 1, row.MetadataVersion);
        Assert.Equal(seed.LifecycleVersion, row.LifecycleVersion);
        Assert.Equal(LibraryLifecycleState.Active, row.LifecycleState);
        Assert.Equal(seed.Size, row.Size);
        Assert.Equal(seed.Sha256, row.Sha256);
        LibraryMissingReassociationOperationRow receipt =
            await fixture.ReadReceiptAsync(operationId, cancellationToken);
        Assert.Equal(seed.AssetId, receipt.AssetId);
        Assert.Equal(seed.OldFilename, receipt.OldRelativePath);
        Assert.Equal(candidateFilename, receipt.NewRelativePath);
        Assert.Equal(seed.MetadataVersion, receipt.PreviousMetadataVersion);
        Assert.Equal(seed.MetadataVersion + 1, receipt.NewMetadataVersion);
        Assert.Equal(seed.Size, receipt.Size);
        Assert.Equal(seed.Sha256, receipt.Sha256);

        MetadataDocument? metadata = await new EfMetadataStore(fixture.Factory)
            .LoadAsync(
                new MetadataOwner(MetadataOwnerKind.MediaAsset, seed.AssetId),
                cancellationToken);
        Assert.NotNull(metadata);
        Assert.Equal(seed.DisplayName, metadata.DisplayName);
        Assert.Equal(seed.MetadataVersion + 1, metadata.Version);
        Assert.Equal(seed.AuthorId, Assert.Single(metadata.Authors).Id);
        Assert.Equal(seed.SeriesId, metadata.Series?.Id);
        Assert.Equal(seed.TagId, Assert.Single(metadata.Tags).Id);

        EBookReaderBookmark bookmark = Assert.Single(
            await bookmarkStore.ListAsync(
                seed.AssetId,
                seed.Size,
                seed.Sha256,
                format,
                cancellationToken));
        Assert.Equal(added.Bookmark!.Id, bookmark.Id);
        Assert.Equal("Keep this bookmark", bookmark.Label);
        Assert.Equal(4, bookmark.PositionIndex0);
        EBookReaderProgress? progress = await progressStore.GetAsync(
            seed.AssetId,
            seed.Size,
            seed.Sha256,
            format,
            cancellationToken);
        Assert.NotNull(progress);
        Assert.Equal(6, progress.PositionIndex0);
        Assert.Equal(10, progress.PositionCount);

        Assert.False(File.Exists(fixture.LibraryPath(oldFilename)));
        Assert.Equal(
            seed.Bytes,
            await File.ReadAllBytesAsync(
                fixture.LibraryPath(candidateFilename),
                cancellationToken));

        LibraryMissingReassociationResult replay =
            await service.ReassociateAsync(request, cancellationToken);
        Assert.Equal(
            LibraryMissingReassociationStatus.Reassociated,
            replay.Status);
        Assert.Equal(seed.MetadataVersion + 1, replay.NewMetadataVersion);
        Assert.Equal(1, await fixture.CountReceiptsAsync(cancellationToken));
        Assert.Equal(
            seed.MetadataVersion + 1,
            (await fixture.ReadAssetAsync(seed.AssetId, cancellationToken))
                .MetadataVersion);
    }

    [Fact]
    public async Task Comparison_and_commit_keep_mislabeled_and_cross_extension_books_out_of_scope()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync();
        AssetSeed mislabeled = await fixture.SeedAssetAsync(
            Guid.NewGuid(),
            MediaKind.Image,
            "mislabeled.pdf",
            "replacement.pdf",
            Fixture.SampleBytes(),
            includeTaxonomy: false,
            cancellationToken);
        LibraryMissingRecordComparisonResult mislabeledComparison =
            await fixture.CompareAsync(
                mislabeled,
                "replacement.pdf",
                cancellationToken);
        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            mislabeledComparison.Status);
        Assert.False(mislabeledComparison.ReassociationEligible);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            mislabeledComparison.ReassociationErrorCode);
        Assert.NotNull(mislabeledComparison.CandidatePath);
        var store = fixture.CreateReassociationStore();
        LibraryMissingReassociationResult mislabeledCommit =
            await store.ReassociateAsync(
                fixture.ReassociationRequest(
                    mislabeled,
                    "replacement.pdf",
                    mislabeledComparison.CandidatePath!,
                    Guid.NewGuid()),
                cancellationToken);
        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            mislabeledCommit.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.UnsupportedRecord,
            mislabeledCommit.ErrorCode);

        AssetSeed crossExtension = await fixture.SeedAssetAsync(
            Guid.NewGuid(),
            MediaKind.EBook,
            "cross.pdf",
            "cross.epub",
            Fixture.SampleBytes(),
            includeTaxonomy: false,
            cancellationToken);
        LibraryMissingRecordComparisonResult crossComparison =
            await fixture.CompareAsync(
                crossExtension,
                "cross.epub",
                cancellationToken);
        Assert.Equal(
            LibraryMissingCandidateComparisonStatus.Match,
            crossComparison.Status);
        Assert.False(crossComparison.ReassociationEligible);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.ExtensionMismatch,
            crossComparison.ReassociationErrorCode);
        var service = new LibraryMissingRecordReassociationService(store);
        LibraryMissingReassociationResult crossCommit =
            await service.ReassociateAsync(
                fixture.ReassociationRequest(
                    crossExtension,
                    "cross.epub",
                    crossComparison.CandidatePath!,
                    Guid.NewGuid()),
                cancellationToken);
        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            crossCommit.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.ExtensionMismatch,
            crossCommit.ErrorCode);

        Assert.Equal(
            mislabeled.OldFilename,
            (await fixture.ReadAssetAsync(
                mislabeled.AssetId,
                cancellationToken)).ActualFilename);
        Assert.Equal(
            crossExtension.OldFilename,
            (await fixture.ReadAssetAsync(
                crossExtension.AssetId,
                cancellationToken)).ActualFilename);
        Assert.Equal(0, await fixture.CountReceiptsAsync(cancellationToken));
    }

    [Fact]
    public async Task Ebook_reassociation_rejects_changed_target_and_reappeared_source_without_writes()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync();
        AssetSeed seed = await fixture.SeedAssetAsync(
            Guid.NewGuid(),
            MediaKind.EBook,
            "book.pdf",
            "renamed.pdf",
            Fixture.SampleBytes(),
            includeTaxonomy: false,
            cancellationToken);
        LibraryMissingRecordComparisonResult comparison =
            await fixture.CompareAsync(
                seed,
                "renamed.pdf",
                cancellationToken);
        Assert.True(comparison.ReassociationEligible);
        var service = new LibraryMissingRecordReassociationService(
            fixture.CreateReassociationStore());

        string targetPath = fixture.LibraryPath("renamed.pdf");
        byte[] changed = seed.Bytes.ToArray();
        changed[0] ^= 0x80;
        await File.WriteAllBytesAsync(targetPath, changed, cancellationToken);
        LibraryMissingReassociationResult changedResult =
            await service.ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    "renamed.pdf",
                    comparison.CandidatePath!,
                    Guid.NewGuid()),
                cancellationToken);
        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            changedResult.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.ContentMismatch,
            changedResult.ErrorCode);
        MediaAssetRow afterChange = await fixture.ReadAssetAsync(
            seed.AssetId,
            cancellationToken);
        Assert.Equal(seed.OldFilename, afterChange.ActualFilename);
        Assert.Equal(seed.MetadataVersion, afterChange.MetadataVersion);

        await File.WriteAllBytesAsync(targetPath, seed.Bytes, cancellationToken);
        await File.WriteAllBytesAsync(
            fixture.LibraryPath(seed.OldFilename),
            seed.Bytes,
            cancellationToken);
        LibraryMissingReassociationResult reappearedResult =
            await service.ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    "renamed.pdf",
                    comparison.CandidatePath!,
                    Guid.NewGuid()),
                cancellationToken);
        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            reappearedResult.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.Reappeared,
            reappearedResult.ErrorCode);
        MediaAssetRow afterReappearance = await fixture.ReadAssetAsync(
            seed.AssetId,
            cancellationToken);
        Assert.Equal(seed.OldFilename, afterReappearance.ActualFilename);
        Assert.Equal(seed.MetadataVersion, afterReappearance.MetadataVersion);
        Assert.Equal(0, await fixture.CountReceiptsAsync(cancellationToken));
    }

    [Fact]
    public async Task Ebook_reassociation_rejects_occupied_target_and_stale_metadata_version()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync();
        AssetSeed seed = await fixture.SeedAssetAsync(
            Guid.NewGuid(),
            MediaKind.EBook,
            "book.pdf",
            "occupied.pdf",
            Fixture.SampleBytes(),
            includeTaxonomy: false,
            cancellationToken);
        LibraryMissingRecordComparisonResult comparison =
            await fixture.CompareAsync(
                seed,
                "occupied.pdf",
                cancellationToken);
        Assert.True(comparison.ReassociationEligible);
        await fixture.InsertOccupiedTargetAsync(
            "occupied.pdf",
            cancellationToken);
        var service = new LibraryMissingRecordReassociationService(
            fixture.CreateReassociationStore());

        LibraryMissingReassociationResult occupied =
            await service.ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    "occupied.pdf",
                    comparison.CandidatePath!,
                    Guid.NewGuid()),
                cancellationToken);
        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            occupied.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.TargetOccupied,
            occupied.ErrorCode);
        Assert.Equal(
            seed.OldFilename,
            (await fixture.ReadAssetAsync(seed.AssetId, cancellationToken))
                .ActualFilename);

        await fixture.SetMetadataVersionAsync(
            seed.AssetId,
            seed.MetadataVersion + 1,
            cancellationToken);
        LibraryMissingReassociationResult stale =
            await service.ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    "occupied.pdf",
                    comparison.CandidatePath!,
                    Guid.NewGuid()),
                cancellationToken);
        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            stale.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.VersionConflict,
            stale.ErrorCode);
        MediaAssetRow row = await fixture.ReadAssetAsync(
            seed.AssetId,
            cancellationToken);
        Assert.Equal(seed.OldFilename, row.ActualFilename);
        Assert.Equal(seed.MetadataVersion + 1, row.MetadataVersion);
        Assert.Equal(0, await fixture.CountReceiptsAsync(cancellationToken));
    }

    [Fact]
    public async Task Concurrent_ebook_reassociation_commits_once_and_rejects_the_other_target()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync();
        AssetSeed seed = await fixture.SeedAssetAsync(
            Guid.NewGuid(),
            MediaKind.EBook,
            "book.pdf",
            "first.pdf",
            Fixture.SampleBytes(),
            includeTaxonomy: false,
            cancellationToken);
        await File.WriteAllBytesAsync(
            fixture.LibraryPath("second.pdf"),
            seed.Bytes,
            cancellationToken);
        LibraryMissingRecordComparisonResult firstComparison =
            await fixture.CompareAsync(seed, "first.pdf", cancellationToken);
        LibraryMissingRecordComparisonResult secondComparison =
            await fixture.CompareAsync(seed, "second.pdf", cancellationToken);
        Assert.True(firstComparison.ReassociationEligible);
        Assert.True(secondComparison.ReassociationEligible);
        var service = new LibraryMissingRecordReassociationService(
            fixture.CreateReassociationStore());

        Task<LibraryMissingReassociationResult> first =
            service.ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    "first.pdf",
                    firstComparison.CandidatePath!,
                    Guid.NewGuid()),
                cancellationToken);
        Task<LibraryMissingReassociationResult> second =
            service.ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    "second.pdf",
                    secondComparison.CandidatePath!,
                    Guid.NewGuid()),
                cancellationToken);
        LibraryMissingReassociationResult[] results =
            await Task.WhenAll(first, second);

        LibraryMissingReassociationResult winner = Assert.Single(
            results,
            item => item.Status
                == LibraryMissingReassociationStatus.Reassociated);
        LibraryMissingReassociationResult loser = Assert.Single(
            results,
            item => item.Status
                == LibraryMissingReassociationStatus.Rejected);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.VersionConflict,
            loser.ErrorCode);
        MediaAssetRow row = await fixture.ReadAssetAsync(
            seed.AssetId,
            cancellationToken);
        Assert.Equal(winner.NewRelativePath, row.ActualFilename);
        Assert.Equal(seed.MetadataVersion + 1, row.MetadataVersion);
        Assert.Equal(1, await fixture.CountReceiptsAsync(cancellationToken));
        Assert.True(File.Exists(fixture.LibraryPath("first.pdf")));
        Assert.True(File.Exists(fixture.LibraryPath("second.pdf")));
        Assert.False(File.Exists(fixture.LibraryPath("book.pdf")));
    }

    [Fact]
    public async Task Ebook_reassociation_honors_blocked_host_reassociation_lease_without_writes()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync();
        AssetSeed seed = await fixture.SeedAssetAsync(
            Guid.NewGuid(),
            MediaKind.EBook,
            "book.epub",
            "renamed.epub",
            Fixture.SampleBytes(),
            includeTaxonomy: false,
            cancellationToken);
        LibraryMissingRecordComparisonResult comparison =
            await fixture.CompareAsync(
                seed,
                "renamed.epub",
                cancellationToken);
        Assert.True(comparison.ReassociationEligible);
        var service = new LibraryMissingRecordReassociationService(
            fixture.CreateReassociationStore(
                LibraryLifecycleStatus.Blocked));

        LibraryMissingReassociationResult result =
            await service.ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    "renamed.epub",
                    comparison.CandidatePath!,
                    Guid.NewGuid()),
                cancellationToken);

        Assert.Equal(
            LibraryMissingReassociationStatus.Rejected,
            result.Status);
        Assert.Equal(
            LibraryMissingReassociationErrorCodes.ActiveOperation,
            result.ErrorCode);
        MediaAssetRow row = await fixture.ReadAssetAsync(
            seed.AssetId,
            cancellationToken);
        Assert.Equal(seed.OldFilename, row.ActualFilename);
        Assert.Equal(seed.MetadataVersion, row.MetadataVersion);
        Assert.Equal(0, await fixture.CountReceiptsAsync(cancellationToken));
    }

    [Fact]
    public async Task Real_sqlite_static_image_reassociation_remains_supported()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;
        await using Fixture fixture = await Fixture.CreateAsync();
        AssetSeed seed = await fixture.SeedAssetAsync(
            Guid.NewGuid(),
            MediaKind.Image,
            "missing.png",
            "restored.PNG",
            Fixture.SampleBytes(),
            includeTaxonomy: false,
            cancellationToken);
        LibraryMissingRecordComparisonResult comparison =
            await fixture.CompareAsync(
                seed,
                "restored.PNG",
                cancellationToken);
        Assert.True(comparison.ReassociationEligible);
        var service = new LibraryMissingRecordReassociationService(
            fixture.CreateReassociationStore());

        LibraryMissingReassociationResult result =
            await service.ReassociateAsync(
                fixture.ReassociationRequest(
                    seed,
                    "restored.PNG",
                    comparison.CandidatePath!,
                    Guid.NewGuid()),
                cancellationToken);

        Assert.Equal(
            LibraryMissingReassociationStatus.Reassociated,
            result.Status);
        Assert.Equal(
            "restored.PNG",
            (await fixture.ReadAssetAsync(seed.AssetId, cancellationToken))
                .ActualFilename);
        Assert.Equal(1, await fixture.CountReceiptsAsync(cancellationToken));
    }

    private static LibraryLifecycleHostScope HostScope() =>
        new(
            SpaceIdentityState.Assigned,
            new SpaceId(Guid.Parse(
                "2a000000-0000-4000-8000-000000000002")),
            Guid.Parse("2a000000-0000-4000-8000-000000000003"));

    private sealed record AssetSeed(
        Guid AssetId,
        string OldFilename,
        string CandidateFilename,
        string DisplayName,
        DateTimeOffset CreatedAtUtc,
        long MetadataVersion,
        long LifecycleVersion,
        long Size,
        string Sha256,
        byte[] Bytes,
        Guid AuthorId,
        Guid SeriesId,
        Guid TagId);

    private sealed class Fixture : IAsyncDisposable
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

        public static byte[] SampleBytes() =>
            Enumerable.Range(0, 4096)
                .Select(index => (byte)((index * 17 + 3) % 251))
                .ToArray();

        public static async Task<Fixture> CreateAsync()
        {
            string root = Directory.CreateTempSubdirectory(
                "tf-d2-").FullName;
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
                await factory.CreateDbContextAsync();
            await context.Database.MigrateAsync();
            context.AppSettings.Add(new AppSettingsRow
            {
                Id = 1,
                InboxDirectory = inboxDirectory,
                LibraryDirectory = libraryDirectory,
                WorkDirectory = workDirectory,
                AutoScanEnabled = false,
                PageRefreshEnabled = false,
                AutoScanIntervalSeconds =
                    RefreshSchedule.DefaultIntervalSeconds,
                PageRefreshIntervalSeconds =
                    RefreshSchedule.DefaultIntervalSeconds,
                UpdatedAtUtc = SeedTime
            });
            await context.SaveChangesAsync();
            return fixture;
        }

        public string LibraryPath(string filename) =>
            Path.Combine(LibraryDirectory, filename);

        public LibraryMissingRecordComparisonService CreateComparisonService() =>
            new(
                new EfLibraryQueryStore(Factory),
                new EfDirectorySettingsStore(Factory),
                new LocalLibraryAvailabilityProbe(Factory),
                new Win32LibraryPathIdentityComparer());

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

        public async Task<AssetSeed> SeedAssetAsync(
            Guid assetId,
            MediaKind mediaKind,
            string oldFilename,
            string candidateFilename,
            byte[] bytes,
            bool includeTaxonomy,
            CancellationToken cancellationToken)
        {
            await File.WriteAllBytesAsync(
                LibraryPath(candidateFilename),
                bytes,
                cancellationToken);
            string sha256 = Convert.ToHexString(
                SHA256.HashData(bytes)).ToUpperInvariant();
            Guid authorId = Guid.NewGuid();
            Guid seriesId = Guid.NewGuid();
            Guid tagId = Guid.NewGuid();
            string suffix = assetId.ToString("N")[..8];
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync(cancellationToken);
            if (includeTaxonomy)
            {
                context.TaxonomyTerms.AddRange(
                    new TaxonomyTermRow
                    {
                        Id = authorId,
                        Kind = "author",
                        DisplayName = $"D2 Author {suffix}",
                        NormalizedName = $"D2 AUTHOR {suffix}",
                        CreatedAtUtc = SeedTime,
                        UpdatedAtUtc = SeedTime
                    },
                    new TaxonomyTermRow
                    {
                        Id = seriesId,
                        Kind = "series",
                        DisplayName = $"D2 Series {suffix}",
                        NormalizedName = $"D2 SERIES {suffix}",
                        CreatedAtUtc = SeedTime,
                        UpdatedAtUtc = SeedTime
                    },
                    new TaxonomyTermRow
                    {
                        Id = tagId,
                        Kind = "tag",
                        DisplayName = $"D2 Tag {suffix}",
                        NormalizedName = $"D2 TAG {suffix}",
                        CreatedAtUtc = SeedTime,
                        UpdatedAtUtc = SeedTime
                    });
                await context.SaveChangesAsync(cancellationToken);
            }

            const string displayName = "D2 Book";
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
                SeriesId = includeTaxonomy ? seriesId : null,
                MetadataVersion = 1,
                LifecycleState = LibraryLifecycleState.Active,
                LifecycleVersion = 1,
                CreatedAtUtc = SeedTime,
                UpdatedAtUtc = SeedTime
            });
            await context.SaveChangesAsync(cancellationToken);
            if (includeTaxonomy)
            {
                context.MediaAssetAuthors.Add(new MediaAssetAuthorRow
                {
                    MediaAssetId = assetId,
                    AuthorId = authorId,
                    Ordinal = 0
                });
                context.MediaAssetTags.Add(new MediaAssetTagRow
                {
                    MediaAssetId = assetId,
                    TagId = tagId,
                    Ordinal = 0
                });
                await context.SaveChangesAsync(cancellationToken);
            }

            return new AssetSeed(
                assetId,
                oldFilename,
                candidateFilename,
                displayName,
                SeedTime,
                MetadataVersion: 1,
                LifecycleVersion: 1,
                bytes.LongLength,
                sha256,
                bytes,
                authorId,
                seriesId,
                tagId);
        }

        public LibraryMissingRecordComparisonRequest ComparisonRequest(
            AssetSeed seed,
            string candidateFilename) =>
            new(
                seed.AssetId,
                seed.OldFilename,
                seed.DisplayName,
                seed.OldFilename,
                seed.MetadataVersion,
                seed.CreatedAtUtc,
                seed.LifecycleVersion,
                LibraryDirectory,
                LibraryPath(candidateFilename));

        public async Task<LibraryMissingRecordComparisonResult> CompareAsync(
            AssetSeed seed,
            string candidateFilename,
            CancellationToken cancellationToken) =>
            await CreateComparisonService().CompareAsync(
                ComparisonRequest(seed, candidateFilename),
                cancellationToken);

        public LibraryMissingRecordReassociationRequest ReassociationRequest(
            AssetSeed seed,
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

        public async Task<MediaAssetRow> ReadAssetAsync(
            Guid assetId,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync(cancellationToken);
            return await context.MediaAssets
                .AsNoTracking()
                .SingleAsync(
                    item => item.Id == assetId,
                    cancellationToken);
        }

        public async Task<LibraryMissingReassociationOperationRow>
            ReadReceiptAsync(
                Guid operationId,
                CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync(cancellationToken);
            return await context.LibraryMissingReassociationOperations
                .AsNoTracking()
                .SingleAsync(
                    item => item.OperationId == operationId,
                    cancellationToken);
        }

        public async Task<long> CountReceiptsAsync(
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync(cancellationToken);
            return await context.LibraryMissingReassociationOperations
                .LongCountAsync(cancellationToken);
        }

        public async Task InsertOccupiedTargetAsync(
            string targetFilename,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync(cancellationToken);
            context.MediaAssets.Add(new MediaAssetRow
            {
                Id = Guid.NewGuid(),
                MediaKind = MediaKind.Image,
                ActualFilename = targetFilename,
                RelativePath = targetFilename,
                NormalizedRelativePath = targetFilename.ToUpperInvariant(),
                StorageRoot = LibraryStorageRoot.Library,
                DisplayName = "Occupied target",
                Size = 1,
                Sha256 = new string('C', 64),
                MetadataVersion = 1,
                LifecycleState = LibraryLifecycleState.Active,
                LifecycleVersion = 1,
                CreatedAtUtc = SeedTime,
                UpdatedAtUtc = SeedTime
            });
            await context.SaveChangesAsync(cancellationToken);
        }

        public async Task SetMetadataVersionAsync(
            Guid assetId,
            long metadataVersion,
            CancellationToken cancellationToken)
        {
            await using MediaDesktopDbContext context =
                await Factory.CreateDbContextAsync(cancellationToken);
            MediaAssetRow asset = await context.MediaAssets.SingleAsync(
                item => item.Id == assetId,
                cancellationToken);
            asset.MetadataVersion = metadataVersion;
            await context.SaveChangesAsync(cancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ContextFactory(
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
            using IRootIdentityHandle libraryRoot =
                resolver.Resolve(libraryRootPath);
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
                        [new LibraryLifecycleIssue(
                            LibraryLifecycleCode.ActiveWork)]));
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

        public string NormalizedRelativePath { get; } =
            normalizedRelativePath;

        public string TargetNormalizedRelativePath { get; } =
            targetNormalizedRelativePath;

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
