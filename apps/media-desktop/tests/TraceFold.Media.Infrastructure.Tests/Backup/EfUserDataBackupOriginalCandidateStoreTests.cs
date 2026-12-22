using TraceFold.Media.Application.Backup;
using TraceFold.Media.Application.Intake;
using TraceFold.Media.Application.Library;
using TraceFold.Media.Application.LibraryLifecycle;
using TraceFold.Media.Infrastructure.Backup;
using TraceFold.Media.Infrastructure.Persistence;
using TraceFold.Media.Infrastructure.Tests.Support;
using Xunit;

namespace TraceFold.Media.Infrastructure.Tests.Backup;

public sealed class EfUserDataBackupOriginalCandidateStoreTests
{
    [Fact]
    public async Task All_filter_includes_registered_comic_assets()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid comicId = await database.SeedFormalAssetAsync(
            "book.cbz",
            "Book",
            metadataVersion: 2,
            mediaKind: MediaKind.Comic);
        var store = new EfUserDataBackupOriginalCandidateStore(
            database.CreateContextFactory());

        UserDataBackupOriginalCandidatePage page =
            await store.SearchAsync(
                new UserDataBackupOriginalCandidateRequest(
                    SearchText: null,
                    LibraryMediaFilter.All,
                    Offset: 0,
                    PageSize: 20),
                TestContext.Current.CancellationToken);

        UserDataBackupOriginalCandidate candidate =
            Assert.Single(page.Items);
        Assert.Equal(comicId, candidate.AssetId);
        Assert.Equal(MediaKind.Comic, candidate.MediaKind);
    }

    [Fact]
    public async Task Comic_filter_selects_only_registered_comic_assets()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid comicId = await database.SeedFormalAssetAsync(
            "book.cbz",
            "Book",
            metadataVersion: 2,
            mediaKind: MediaKind.Comic);
        await database.SeedFormalAssetAsync(
            "cover.jpg",
            "Cover",
            metadataVersion: 1,
            mediaKind: MediaKind.Image);
        var store = new EfUserDataBackupOriginalCandidateStore(
            database.CreateContextFactory());

        UserDataBackupOriginalCandidatePage page =
            await store.SearchAsync(
                new UserDataBackupOriginalCandidateRequest(
                    SearchText: null,
                    LibraryMediaFilter.Comic,
                    Offset: 0,
                    PageSize: 20),
                TestContext.Current.CancellationToken);

        Assert.Equal(1L, page.TotalCount);
        UserDataBackupOriginalCandidate candidate =
            Assert.Single(page.Items);
        Assert.Equal(comicId, candidate.AssetId);
        Assert.Equal(MediaKind.Comic, candidate.MediaKind);
    }

    [Fact]
    public async Task Candidate_page_reads_only_registered_library_rows()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid photoId = await database.SeedFormalAssetAsync(
            "photo.jpg",
            "Zulu",
            metadataVersion: 7,
            mediaKind: MediaKind.Image);
        Guid videoId = await database.SeedFormalAssetAsync(
            "clip.mp4",
            "Alpha",
            metadataVersion: 3,
            mediaKind: MediaKind.Video);
        Guid thirdId = await database.SeedFormalAssetAsync(
            "other.png",
            "Mike",
            metadataVersion: 1,
            mediaKind: MediaKind.Image);
        var store = new EfUserDataBackupOriginalCandidateStore(
            database.CreateContextFactory());

        UserDataBackupOriginalCandidatePage firstPage =
            await store.SearchAsync(
                new UserDataBackupOriginalCandidateRequest(
                    SearchText: null,
                    LibraryMediaFilter.All,
                    Offset: 0,
                    PageSize: 2),
                TestContext.Current.CancellationToken);
        UserDataBackupOriginalCandidatePage secondPage =
            await store.SearchAsync(
                new UserDataBackupOriginalCandidateRequest(
                    SearchText: null,
                    LibraryMediaFilter.All,
                    Offset: 2,
                    PageSize: 2),
                TestContext.Current.CancellationToken);
        UserDataBackupOriginalCandidatePage images =
            await store.SearchAsync(
                new UserDataBackupOriginalCandidateRequest(
                    SearchText: "photo",
                    LibraryMediaFilter.Image,
                    Offset: 0,
                    PageSize: 20),
                TestContext.Current.CancellationToken);

        Assert.Equal(3L, firstPage.TotalCount);
        Assert.Equal(2, firstPage.NextOffset);
        Assert.Equal(videoId, firstPage.Items[0].AssetId);
        Assert.Equal(thirdId, firstPage.Items[1].AssetId);
        Assert.Single(secondPage.Items);
        Assert.Equal(photoId, secondPage.Items[0].AssetId);
        Assert.Null(secondPage.NextOffset);
        Assert.Equal(1L, images.TotalCount);
        Assert.Equal(photoId, Assert.Single(images.Items).AssetId);
    }

    [Fact]
    public async Task Selected_ids_map_in_request_order_without_reading_media_files()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid firstId = await database.SeedFormalAssetAsync(
            "first.jpg",
            "First",
            metadataVersion: 5,
            mediaKind: MediaKind.Image);
        Guid secondId = await database.SeedFormalAssetAsync(
            "second.mp4",
            "Second",
            metadataVersion: 8,
            mediaKind: MediaKind.Video);
        var store = new EfUserDataBackupOriginalCandidateStore(
            database.CreateContextFactory());

        UserDataBackupOriginalSelectionResolution result =
            await store.ResolveAsync(
                [secondId, firstId],
                TestContext.Current.CancellationToken);

        Assert.Empty(result.MissingAssetIds);
        Assert.Collection(
            result.Selections,
            item =>
            {
                Assert.Equal(UserDataBackupOriginalRootKey.Library, item.RootKey);
                Assert.Equal(
                    $"{secondId:N}/second.mp4",
                    item.RelativePath);
                Assert.Equal("8", item.Version);
                Assert.Equal(1L, item.ExpectedByteLength);
                Assert.True(
                    UserDataBackupOriginalSelectionPolicy.IsSha256(
                        item.ExpectedSha256));
            },
            item =>
            {
                Assert.Equal(UserDataBackupOriginalRootKey.Library, item.RootKey);
                Assert.Equal(
                    $"{firstId:N}/first.jpg",
                    item.RelativePath);
                Assert.Equal("5", item.Version);
                Assert.Equal(1L, item.ExpectedByteLength);
                Assert.True(
                    UserDataBackupOriginalSelectionPolicy.IsSha256(
                        item.ExpectedSha256));
            });
    }

    [Fact]
    public async Task Missing_selected_ids_are_reported_without_unbounded_scan()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid presentId = await database.SeedFormalAssetAsync(
            "present.jpg",
            "Present",
            metadataVersion: 2,
            mediaKind: MediaKind.Image);
        var missingId = Guid.Parse("99999999-9999-4999-8999-999999999999");
        var store = new EfUserDataBackupOriginalCandidateStore(
            database.CreateContextFactory());

        UserDataBackupOriginalSelectionResolution result =
            await store.ResolveAsync(
                [presentId, missingId],
                TestContext.Current.CancellationToken);

        Assert.Equal(
            $"{presentId:N}/present.jpg",
            Assert.Single(result.Selections).RelativePath);
        Assert.Equal(missingId, Assert.Single(result.MissingAssetIds));
    }

    [Fact]
    public async Task Software_package_originals_are_not_offered_or_claimed_supported()
    {
        await using TestMediaDatabase database =
            await TestMediaDatabase.CreateAsync();
        await database.MigrateAsync();
        Guid imageId = await database.SeedFormalAssetAsync(
            "photo.jpg",
            "Photo",
            metadataVersion: 1,
            mediaKind: MediaKind.Image);
        Guid softwareId = Guid.NewGuid();
        await using (MediaDesktopDbContext context =
                     database.CreateContextFactory().CreateDbContext())
        {
            DateTimeOffset now =
                new(2026, 10, 30, 22, 0, 0, TimeSpan.Zero);
            context.MediaAssets.Add(new MediaAssetRow
            {
                Id = softwareId,
                MediaKind = MediaKind.Software,
                ActualFilename = "package",
                RelativePath = $"software/{softwareId:N}",
                NormalizedRelativePath =
                    $"SOFTWARE/{softwareId:N}",
                StorageRoot = LibraryStorageRoot.Software,
                DisplayName = "Package",
                Size = 1,
                Sha256 = new string('A', 64),
                MetadataVersion = 0,
                LifecycleState = LibraryLifecycleState.Active,
                LifecycleVersion = 1,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
            await context.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }

        var store = new EfUserDataBackupOriginalCandidateStore(
            database.CreateContextFactory());
        UserDataBackupOriginalCandidatePage page =
            await store.SearchAsync(
                new(
                    SearchText: null,
                    LibraryMediaFilter.All,
                    Offset: 0,
                    PageSize: 20),
                TestContext.Current.CancellationToken);

        Assert.Equal(1L, page.TotalCount);
        Assert.Equal(imageId, Assert.Single(page.Items).AssetId);
        UserDataBackupException error =
            await Assert.ThrowsAsync<UserDataBackupException>(
                () => store.ResolveAsync(
                    [softwareId],
                    TestContext.Current.CancellationToken));
        Assert.Equal(
            "backup.original_software_unsupported",
            error.Code);
    }
}

